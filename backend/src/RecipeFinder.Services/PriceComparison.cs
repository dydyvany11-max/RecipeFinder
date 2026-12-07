using System.Text.RegularExpressions;
using RecipeFinder.Domain;

namespace RecipeFinder.Services;

public sealed record PriceObservation(string Store, string StoreAddress, string City, string StoreId,
    string Product, string? ProductCode, string? Category, string? PricePer, decimal Price,
    decimal? PackageAmount, string? PackageUnit, string? PackageLabel, DateOnly ObservedOn, long? ProofId);
public sealed record PriceSample(IReadOnlyList<PriceObservation> Observations, bool IsPartial);
public sealed record ComparedPrice(string Store, string StoreAddress, string Product, decimal Price,
    decimal Quantity, string Unit, decimal UnitPrice, DateOnly ObservedOn, string? SourceUrl);
public sealed record IngredientComparison(string ItemId, string Ingredient, string Status, IReadOnlyList<ComparedPrice> Offers);
public sealed record PriceComparisonResult(string City, string Currency, DateOnly Since, bool IsPartial,
    IReadOnlyList<IngredientComparison> Items);

public interface IObservedPrices
{
    Task<PriceSample> ReadAsync(DateOnly since, CancellationToken ct);
}

public sealed class PriceComparison(IPersonalStore personal, IObservedPrices prices, TimeProvider clock)
{
    public async Task<PriceComparisonResult> CompareAsync(string actor, string? city, CancellationToken ct)
    {
        city = city?.Trim();
        if (city is not { Length: >= 2 and <= 80 } || city.Any(char.IsControl))
            throw new RuleException("Укажите город для сравнения цен.");
        var list = await personal.ShoppingAsync(actor, ct);
        var items = list.Items.Where(i => !i.Checked).ToArray();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var since = today.AddDays(-90);
        if (items.Length == 0) return new(city, "RUB", since, false, []);
        var result = await prices.ReadAsync(since, ct);
        var local = result.Observations.Where(p => NormalizeCity(p.City) == NormalizeCity(city) &&
            p.ObservedOn >= since && p.ObservedOn <= today).ToArray();
        return new(city, "RUB", since, result.IsPartial, items.Select(i => CompareItem(i, local)).ToArray());
    }

    private static IngredientComparison CompareItem(ShoppingItem item, IReadOnlyList<PriceObservation> observations)
    {
        var rule = Rules.FirstOrDefault(r => r.Names.Contains(Normalize(item.Name)));
        var unit = item.Unit switch { "g" or "kg" => "kg", "ml" or "l" => "l", "pc" => "pc", _ => null };
        if (rule is null || unit is null) return new(item.Id, item.Name, "unsupported", []);

        var offers = observations
            .Where(p => IsMatch(rule, p))
            // A newer price for the same package at the same store replaces the older observation.
            .GroupBy(p => (p.StoreId, p.ProductCode ?? p.Product, p.PricePer, p.PackageAmount, p.PackageUnit, p.PackageLabel))
            .Select(g => g.OrderByDescending(p => p.ObservedOn).ThenByDescending(p => p.ProofId).First())
            .Select(p => ToOffer(p, unit))
            .OfType<ComparedPrice>()
            .OrderBy(o => o.UnitPrice)
            .ThenByDescending(o => o.ObservedOn)
            .Take(5)
            .ToArray();
        return new(item.Id, item.Name, offers.Length == 0 ? "no_data" : "found", offers);
    }

    private static bool IsMatch(MatchRule rule, PriceObservation p)
    {
        if (p.Category is not null) return p.Category == rule.Category;
        var name = Normalize(p.Product).TrimStart('«', '"');
        return Regex.IsMatch(name, rule.ProductPattern, RegexOptions.CultureInvariant) &&
            !Regex.IsMatch(name, rule.Exclusion, RegexOptions.CultureInvariant);
    }

    private static ComparedPrice? ToOffer(PriceObservation p, string requestedUnit)
    {
        var quantity = p.PricePer switch
        {
            "KILOGRAM" => (1m, "kg"),
            "LITER" or "LITRE" => (1m, "l"),
            "UNIT" => (1m, "pc"),
            null or "" => ReadPackage(p, requestedUnit),
            _ => (0m, "")
        };
        if (quantity.Item1 is <= 0 or > 10000 || quantity.Item2 != requestedUnit || p.Price is <= 0 or > 1000000)
            return null;
        return new(p.Store, p.StoreAddress, p.Product, p.Price, quantity.Item1, requestedUnit,
            p.Price / quantity.Item1, p.ObservedOn,
            p.ProofId is > 0 ? $"https://prices.openfoodfacts.org/app/proofs/{p.ProofId}" : null);
    }

    private static (decimal, string) ReadPackage(PriceObservation p, string requestedUnit)
    {
        if (p.PackageAmount is { } amount && p.PackageUnit is { } unit)
            return ConvertUnit(amount, unit.ToLowerInvariant());
        var label = Normalize(p.PackageLabel ?? "");
        var match = Regex.Match(label, @"\A([0-9]+(?:[.,][0-9]+)?)\s*(кг|kg|г|g|мл|ml|л|l|шт\.?|pcs?|)\z");
        if (!match.Success || !decimal.TryParse(match.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out amount)) return (0, "");
        unit = match.Groups[2].Value;
        return ConvertUnit(amount, unit.Length == 0 && requestedUnit == "pc" ? "pc" : unit);
    }

    private static (decimal, string) ConvertUnit(decimal quantity, string unit) => unit switch
    {
        "g" or "г" => (quantity / 1000, "kg"),
        "kg" or "кг" => (quantity, "kg"),
        "ml" or "мл" => (quantity / 1000, "l"),
        "l" or "л" => (quantity, "l"),
        "pc" or "pcs" or "шт" or "шт." => (quantity, "pc"),
        _ => (0, "")
    };

    private static string Normalize(string s) => Regex.Replace(s.Trim().ToLowerInvariant().Replace('ё', 'е'), @"\s+", " ");
    private static string NormalizeCity(string s) => Regex.Replace(Normalize(s), @"\Aг\.?\s+", "").Replace('–', '-').Replace('‑', '-');

    private sealed record MatchRule(string[] Names, string Category, string ProductPattern, string Exclusion);
    private static readonly MatchRule[] Rules =
    [
        new(["огурец", "огурцы"], "en:cucumbers", "^огур(ец|цы)\\b", "марин|солен|консерв|корейск|салат"),
        new(["томат", "томаты", "помидор", "помидоры"], "en:tomatoes", "^(томат|помидор)(ы)?\\b", "марин|солен|консерв|вялен|сушен|соус|паста|сок"),
        new(["яйцо", "яйца", "яйцо куриное"], "en:chicken-eggs", "^яйц[ао] курин", "варен|порошок|марин"),
        new(["молоко"], "en:milks", "^молоко\\b", "сгущ|сухое|кокос|овся|соев|миндал|безлакт|шоколад"),
        new(["мука", "мука пшеничная"], "en:wheat-flours", "^мука пшенич", "смесь|блинн"),
        new(["рис"], "en:rices", "^рис\\b", "вкус|соус|каша|смесь|готов"),
        new(["макароны", "паста"], "en:dry-pastas", "^(макаронные изделия|макароны|спагетти)\\b", "соус|готов"),
        new(["банан", "бананы"], "en:bananas", "^банан(ы)?\\b", "суш|чипс|пюре"),
        new(["картофель", "картошка"], "en:potatoes", "^картофель\\b", "фри|суш|консерв|пюре|заморож"),
        new(["морковь"], "en:carrots", "^морковь\\b", "корейск|салат|пюре|марин|заморож"),
        new(["овсяные хлопья"], "en:oat-flakes", "^(овсяные хлопья|хлопья овсяные)\\b", "вкус|сахар|ягод|шоколад"),
        new(["творог"], "en:tl-vorog", "^творог\\b", "вкус|фрукт|ягод|ванил"),
    ];
}
