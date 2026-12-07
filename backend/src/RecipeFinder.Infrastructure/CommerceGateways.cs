using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using RecipeFinder.Domain;
using RecipeFinder.Services;
namespace RecipeFinder.Infrastructure;

public sealed class DemoCommerce(TimeProvider clock) : IPaymentGateway, IDeliveryGateway
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    Task<PaymentState> IPaymentGateway.CreateAsync(DeliveryOrder order, CancellationToken ct) =>
        Task.FromResult(new PaymentState(order.Id, "pending", null, order.GoodsTotal + order.DeliveryFee!.Value, order.Id));
    Task<PaymentState> IPaymentGateway.GetAsync(DeliveryOrder order, CancellationToken ct) =>
        Task.FromResult(new PaymentState(order.Id, order.PaymentStatus, null, order.GoodsTotal + order.DeliveryFee!.Value, order.Id));
    public Task<DeliveryQuote> QuoteAsync(DeliveryOrder order, CancellationToken ct) =>
        Task.FromResult(new DeliveryQuote(order.Id, "ready_for_approval", 19900, Now.AddMinutes(30)));
    public Task<DeliveryQuote> GetAsync(DeliveryOrder order, CancellationToken ct)
    {
        var status = order.DeliveryStatus;
        if (order.DispatchedAt is { } sent)
        {
            var elapsed = Now - sent;
            status = elapsed.TotalSeconds >= 35 ? "delivered_finish" : elapsed.TotalSeconds >= 12 ? "pickuped" : "performer_lookup";
        }
        return Task.FromResult(new DeliveryQuote(order.Id, status, order.DeliveryFee, order.QuoteValidUntil));
    }
    public Task<DeliveryQuote> DispatchAsync(DeliveryOrder order, CancellationToken ct) =>
        Task.FromResult(new DeliveryQuote(order.Id, "performer_lookup", order.DeliveryFee, order.QuoteValidUntil));
}

public sealed record YooKassaOptions(string ShopId, string Secret, string ReturnUrl, bool Test, int? VatCode);
public sealed class YooKassaGateway(HttpClient http, YooKassaOptions options) : IPaymentGateway
{
    public async Task<PaymentState> CreateAsync(DeliveryOrder order, CancellationToken ct)
    {
        var confirmation = new { type = "redirect", return_url = options.ReturnUrl };
        var amount = new { value = ProviderJson.Money(order.GoodsTotal + order.DeliveryFee!.Value), currency = "RUB" };
        var receiptItems = order.Items.Select(i => new
        {
            description = i.Name, quantity = i.Packs.ToString(CultureInfo.InvariantCulture),
            amount = new { value = ProviderJson.Money(i.PackPrice), currency = "RUB" }, vat_code = options.VatCode,
            payment_mode = "full_payment", payment_subject = "commodity"
        });
        if (order.DeliveryFee > 0)
            receiptItems = receiptItems.Append(new
            {
                description = "Доставка", quantity = "1",
                amount = new { value = ProviderJson.Money(order.DeliveryFee.Value), currency = "RUB" }, vat_code = options.VatCode,
                payment_mode = "full_payment", payment_subject = "service"
            });
        var body = new Dictionary<string, object>
        {
            ["amount"] = amount, ["confirmation"] = confirmation, ["capture"] = true,
            ["description"] = "RecipeFinder " + order.Id, ["metadata"] = new { order_id = order.Id }
        };
        if (options.VatCode is not null)
            body["receipt"] = new { customer = new { phone = order.Recipient.Phone[1..] }, items = receiptItems };
        using var request = Request(HttpMethod.Post, "payments", body);
        request.Headers.Add("Idempotence-Key", order.Id);
        using var data = await ProviderJson.SendAsync(http, request, "ЮKassa", ct);
        return Read(data.RootElement);
    }

    public async Task<PaymentState> GetAsync(DeliveryOrder order, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, "payments/" + Uri.EscapeDataString(order.PaymentId!));
        using var data = await ProviderJson.SendAsync(http, request, "ЮKassa", ct);
        return Read(data.RootElement);
    }

    private HttpRequestMessage Request(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, new Uri("https://api.yookassa.ru/v3/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(options.ShopId + ":" + options.Secret)));
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private PaymentState Read(JsonElement data)
    {
        var amount = data.At("amount");
        var status = data.Text("status");
        var id = data.Text("id");
        if (amount.Text("currency") != "RUB" || data.At("test").ValueKind != (options.Test ? JsonValueKind.True : JsonValueKind.False)
            || id is not { Length: > 0 } || status is not ("pending" or "waiting_for_capture" or "succeeded" or "canceled")
            || (status == "succeeded" && data.At("paid").ValueKind != JsonValueKind.True)
            || ProviderJson.Kopecks(amount.Text("value")) is not { } kopecks)
            throw new RuleException("ЮKassa вернула неожиданный статус, сумму или режим платежа.", 502);
        var url = data.At("confirmation").Text("confirmation_url");
        if (url is not null && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != "https"
            || parsed.UserInfo.Length != 0 || !parsed.IsDefaultPort))
            throw new RuleException("Получена некорректная ссылка оплаты.", 502);
        return new(id, status, url, kopecks, data.At("metadata").Text("order_id") ?? "");
    }
}

public sealed record YandexOptions(string Token, DeliveryAddress Pickup);
public sealed class YandexDeliveryGateway(HttpClient http, YandexOptions options, TimeProvider clock) : IDeliveryGateway
{
    public async Task<DeliveryQuote> QuoteAsync(DeliveryOrder order, CancellationToken ct)
    {
        // A claim is an estimate until accepted. Never request auto_accept.
        var body = new
        {
            items = order.Items.Select((item, index) => new
            {
                extra_id = order.Id + "-" + (index + 1), pickup_point = 1, dropoff_point = 2,
                title = item.Name, quantity = item.Packs, cost_value = ProviderJson.Money(item.PackPrice), cost_currency = "RUB"
            }),
            route_points = new[] { Point(1, "source", options.Pickup, order.Id), Point(2, "destination", order.Recipient, order.Id) },
            client_requirements = new { taxi_class = "express" },
            emergency_contact = new { name = options.Pickup.Name, phone = options.Pickup.Phone },
            skip_client_notify = true
        };
        using var data = await PostAsync("create", "request_id", order.Id, body, ct);
        return Read(data.RootElement);
    }

    public async Task<DeliveryQuote> GetAsync(DeliveryOrder order, CancellationToken ct)
    {
        using var data = await ClaimAsync(order, ct);
        return Read(data.RootElement);
    }

    public async Task<DeliveryQuote> DispatchAsync(DeliveryOrder order, CancellationToken ct)
    {
        using var info = await ClaimAsync(order, ct);
        var current = Read(info.RootElement);
        if (CheckoutService.IsDispatched(current.Status)) return current;
        if (current.ClaimId != order.ClaimId || current.Status != "ready_for_approval" || current.Fee != order.DeliveryFee ||
            current.ValidUntil is not { } valid || valid <= clock.GetUtcNow().UtcDateTime ||
            !info.RootElement.At("version").TryGetInt64(out var version))
            throw new RuleException("Предложение доставки изменилось. Курьер ещё не вызван.", 409);
        using var data = await PostAsync("accept", "claim_id", current.ClaimId, new { version }, ct);
        return Read(data.RootElement);
    }

    private static object Point(int id, string type, DeliveryAddress address, string orderId) => new
    {
        point_id = id, visit_order = id, type, external_order_id = orderId,
        contact = new { name = address.Name, phone = address.Phone },
        address = new { fullname = address.Address, comment = address.Comment }
    };

    private Task<JsonDocument> ClaimAsync(DeliveryOrder order, CancellationToken ct) =>
        PostAsync("info", "claim_id", order.ClaimId!, new { }, ct);

    private async Task<JsonDocument> PostAsync(string action, string key, string value, object body, CancellationToken ct)
    {
        var url = "https://b2b.taxi.yandex.net/b2b/cargo/integration/v2/claims/" + action + "?" + key + "=" + Uri.EscapeDataString(value);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
        request.Headers.AcceptLanguage.ParseAdd("ru");
        return await ProviderJson.SendAsync(http, request, "Яндекс Доставка", ct);
    }

    private DeliveryQuote Read(JsonElement data)
    {
        var id = data.Text("id"); var status = data.Text("status");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(status))
            throw new RuleException("Яндекс Доставка вернула неполную заявку.", 502);
        var pricing = data.At("pricing"); var offer = pricing.At("offer");
        var fee = pricing.Text("currency") == "RUB" ? ProviderJson.Kopecks(offer.Text("price_with_vat")) : null;
        var valid = offer.At("valid_until");
        DateTime? until = valid.ValueKind == JsonValueKind.String && valid.TryGetDateTimeOffset(out var value)
            ? value.UtcDateTime : null;
        // Without a price including tax and a known validity period, don't charge the customer.
        return new(id, status, status == "ready_for_approval" && until > clock.GetUtcNow().UtcDateTime ? fee : null, until);
    }
}

internal static class ProviderJson
{
    public static string Money(long kopecks) => (kopecks / 100m).ToString("F2", CultureInfo.InvariantCulture);
    public static long? Kopecks(string? value) => decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
        && amount is >= 0 and <= 1_000_000 && amount * 100 == decimal.Truncate(amount * 100) ? (long)(amount * 100) : null;
    public static JsonElement At(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
    public static string? Text(this JsonElement element, string name) => element.At(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    public static async Task<JsonDocument> SendAsync(HttpClient client, HttpRequestMessage request, string provider, CancellationToken ct)
    {
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.Conflict)
                    throw new RuleException(provider + " вернула конфликт состояния. Обновите заказ перед повтором.", 409);
                throw new RuleException(provider + " сейчас не смогла выполнить операцию.", 502);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new RuleException(provider + " не ответила. Обновите заказ или повторите ту же операцию.", 502);
        }
    }
}
