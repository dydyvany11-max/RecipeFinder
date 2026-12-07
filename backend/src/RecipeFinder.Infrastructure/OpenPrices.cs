using System.Globalization;
using System.Net;
using System.Text.Json;
using RecipeFinder.Domain;
using RecipeFinder.Services;

namespace RecipeFinder.Infrastructure;

public sealed class OpenPrices(Func<HttpClient> createClient, TimeProvider clock) : IObservedPrices
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private Entry? cached;
    private DateTimeOffset retryAfter;
    private sealed record Entry(DateOnly Since, DateTimeOffset Expires, PriceSample Sample);

    public async Task<PriceSample> ReadAsync(DateOnly since, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            if (cached is { } value && value.Since == since && value.Expires > now) return value.Sample;
            if (retryAfter > now) throw Unavailable();
            try
            {
                var sample = await ReadProviderAsync(since, ct);
                cached = new(since, clock.GetUtcNow().AddMinutes(30), sample);
                return sample;
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException or RuleException ||
                (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                retryAfter = clock.GetUtcNow().AddMinutes(1);
                throw Unavailable();
            }
        }
        finally { gate.Release(); }
    }

    private async Task<PriceSample> ReadProviderAsync(DateOnly since, CancellationToken ct)
    {
        using var client = createClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        const int maxPages = 8;
        var observations = new List<PriceObservation>();
        for (var page = 1; page <= maxPages; page++)
        {
            var date = since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var url = $"api/v1/prices?currency=RUB&location__osm_address_country_code=RU&duplicate_of__isnull=true&date__gte={date}&order_by=-date&size=100&page={page}";
            using var response = await client.GetAsync(url, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            var items = json.RootElement.At("items");
            var pages = json.RootElement.At("pages");
            if (items.ValueKind != JsonValueKind.Array || pages.ValueKind != JsonValueKind.Number || !pages.TryGetInt32(out var count))
                throw Unavailable();
            foreach (var item in items.EnumerateArray())
                if (Parse(item) is { } observation) observations.Add(observation);
            if (page >= count) return new(observations, false);
        }
        return new(observations, true);
    }

    private static PriceObservation? Parse(JsonElement e)
    {
        var location = e.At("location"); var product = e.At("product");
        var city = location.Text("osm_address_city");
        var store = location.Text("osm_name") ?? location.Text("osm_brand");
        var category = e.Text("category_tag");
        var name = WebUtility.HtmlDecode(product.Text("product_name") ?? e.Text("product_name") ?? (category is null ? "" : "Весовой продукт"));
        var locationId = Integer(e.At("location_id"));
        if (e.Text("currency") != "RUB" || location.Text("osm_address_country_code") != "RU" ||
            string.IsNullOrWhiteSpace(city) || string.IsNullOrWhiteSpace(store) || string.IsNullOrWhiteSpace(name) ||
            locationId is not > 0 || !DateOnly.TryParseExact(e.Text("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            Number(e.At("price")) is not { } price || e.At("price_is_discounted").ValueKind == JsonValueKind.True)
            return null;
        // A receipt row with several units may contain the price of the whole row. Only use unambiguous rows.
        if (Number(e.At("receipt_quantity")) is { } count && count != 1) return null;
        return new(store, location.Text("osm_display_name") ?? store, city, locationId.Value.ToString(CultureInfo.InvariantCulture),
            name, e.Text("product_code"), category, e.Text("price_per"), price, Number(product.At("product_quantity")),
            product.Text("product_quantity_unit"), product.Text("quantity"), date, Integer(e.At("proof_id")));
    }

    private static decimal? Number(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetDecimal(out var value)) return value;
        return e.ValueKind == JsonValueKind.String && decimal.TryParse(e.GetString(), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value) ? value : null;
    }

    private static long? Integer(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var value) ? value : null;
    private static RuleException Unavailable() => new("Источник цен временно недоступен. Попробуйте позже.", 503);
}
