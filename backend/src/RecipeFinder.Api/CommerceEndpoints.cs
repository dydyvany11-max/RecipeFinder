using System.Security.Claims;
using System.Text.Json;
using RecipeFinder.Domain;
using RecipeFinder.Infrastructure;
using RecipeFinder.Services;
namespace RecipeFinder.Api;

public static class CommerceEndpoints
{
    public static void AddCommerce(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Commerce");
        var mode = config["Mode"] ?? "demo";
        if (mode is not ("demo" or "yookassa-test" or "live")) throw new InvalidOperationException("Unknown Commerce mode.");
        var catalogPath = config["CatalogPath"];
        var products = mode == "demo" || (mode == "yookassa-test" && !File.Exists(catalogPath))
            ? DemoProducts : ReadProducts(catalogPath);
        builder.Services.AddSingleton(new CheckoutSettings(mode, products));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IOrderStore, MongoOrderStore>();
        builder.Services.AddScoped<CheckoutService>();
        builder.Services.AddScoped<PriceComparison>();
        builder.Services.AddSingleton<IObservedPrices>(sp => new OpenPrices(
            () => sp.GetRequiredService<IHttpClientFactory>().CreateClient("open-prices"), sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddHttpClient("open-prices", client =>
        {
            client.BaseAddress = new Uri("https://prices.openfoodfacts.org/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RecipeFinder/1.0");
            client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddSingleton<DemoCommerce>();
        builder.Services.AddHttpClient("commerce", c => c.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        if (mode == "demo")
        {
            builder.Services.AddSingleton<IPaymentGateway>(sp => sp.GetRequiredService<DemoCommerce>());
            builder.Services.AddSingleton<IDeliveryGateway>(sp => sp.GetRequiredService<DemoCommerce>());
            return;
        }

        string Required(string key) => config[key] is { Length: > 0 } value ? value :
            throw new InvalidOperationException("Missing Commerce:" + key);
        var returnUrl = Required("ReturnUrl");
        var localEmulatorReturn = mode == "yookassa-test" && returnUrl == "http://10.0.2.2:18080/payment-return";
        if (!localEmulatorReturn && (!Uri.TryCreate(returnUrl, UriKind.Absolute, out var address) ||
            address.Scheme != "https" || address.UserInfo.Length != 0))
            throw new InvalidOperationException("Commerce:ReturnUrl must be an HTTPS URL or the local emulator return in test mode.");
        int? vat = null;
        if (int.TryParse(config["VatCode"], out var code) && code is >= 1 and <= 12) vat = code;
        else if (mode == "live" || !string.IsNullOrWhiteSpace(config["VatCode"]))
            throw new InvalidOperationException("Set Commerce:VatCode to your merchant's YooKassa VAT code.");
        var secret = Required("Secret");
        var expectedPrefix = mode == "live" ? "live_" : "test_";
        if (!secret.StartsWith(expectedPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Commerce:Secret does not match the configured payment mode.");
        var yookassa = new YooKassaOptions(Required("ShopId"), secret, returnUrl, mode == "yookassa-test", vat);
        builder.Services.AddScoped<IPaymentGateway>(sp => new YooKassaGateway(sp.GetRequiredService<IHttpClientFactory>().CreateClient("commerce"), yookassa));
        if (mode == "yookassa-test")
        {
            builder.Services.AddScoped<IDeliveryGateway>(sp => sp.GetRequiredService<DemoCommerce>());
            return;
        }
        var yandex = new YandexOptions(Required("YandexToken"), new(Required("PickupName"), Required("PickupPhone"), Required("PickupAddress"), config["PickupComment"]));
        builder.Services.AddScoped<IDeliveryGateway>(sp => new YandexDeliveryGateway(sp.GetRequiredService<IHttpClientFactory>().CreateClient("commerce"), yandex, TimeProvider.System));
    }

    public static void MapCommerce(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/orders").RequireAuthorization().WithTags("08 · Заказы");
        static string User(HttpContext c) => c.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        app.MapGet("/api/v1/shopping/prices", (string? city, HttpContext c, PriceComparison service, CancellationToken ct) =>
        {
            c.Response.Headers.CacheControl = "private, no-store";
            return service.CompareAsync(User(c), city, ct);
        }).RequireAuthorization().RequireRateLimiting("checkout").WithSummary("Сравнить наблюдаемые цены в городе");
        group.MapGet("/options", (CheckoutSettings settings) => new { settings.Mode }).WithSummary("Режим оформления заказов");
        group.MapGet("/", async (HttpContext c, CheckoutService service, CancellationToken ct) =>
            (await service.ListAsync(User(c), ct)).Select(View)).WithSummary("Мои заказы");
        group.MapGet("/{id}", async (string id, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.GetAsync(User(c), id, ct))).WithSummary("Заказ по номеру");
        group.MapPost("/", async (CheckoutInput input, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.CreateAsync(User(c), input, ct))).RequireRateLimiting("checkout").WithSummary("Создать черновик из списка покупок");
        group.MapPost("/{id}/quote", async (string id, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.QuoteAsync(User(c), id, ct))).RequireRateLimiting("checkout").WithSummary("Рассчитать цену доставки");
        group.MapPost("/{id}/payment", async (string id, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.PayAsync(User(c), id, ct))).RequireRateLimiting("checkout").WithSummary("Начать оплату");
        group.MapPost("/{id}/sync", async (string id, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.SyncAsync(User(c), id, ct))).RequireRateLimiting("checkout").WithSummary("Проверить оплату и доставку");
        group.MapPost("/{id}/dispatch", async (string id, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.DispatchAsync(User(c), id, ct))).RequireRateLimiting("checkout").WithSummary("Подтвердить отправку после оплаты");
        if (app.Services.GetRequiredService<CheckoutSettings>().Mode == "demo")
            group.MapPost("/{id}/demo-payment", async (string id, DemoPayment input, HttpContext c, CheckoutService service, CancellationToken ct) =>
                View(await service.DemoPaymentAsync(User(c), id, input.Approve, ct))).WithSummary("Имитировать результат оплаты");
        group.MapPost("/{id}/cancel", async (string id, HttpContext c, CheckoutService service, CancellationToken ct) =>
            View(await service.CancelDraftAsync(User(c), id, ct))).WithSummary("Отменить неоплаченный черновик");
        app.MapGet("/payment-return", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Content("""
                <!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Вернуться в RecipeFinder</title><body style="font:1.05rem system-ui;background:#f8f6ee;color:#30352b;margin:2rem">
                <main><h1>Вернуться к заказу</h1><p>RecipeFinder проверит результат оплаты после возвращения в приложение.</p>
                <a href="recipefinder://payment-return">Открыть RecipeFinder</a>
                <p>Если ссылка не открылась, переключись обратно в приложение.</p></main></body></html>
                """, "text/html; charset=utf-8");
        })
            .ExcludeFromDescription();
    }

    private static OrderResponse View(DeliveryOrder o) => new(
        o.Id, o.Mode, o.Recipient, o.Items, o.Unavailable, o.GoodsTotal, o.DeliveryFee,
        o.DeliveryFee is { } fee ? o.GoodsTotal + fee : null, "RUB",
        o.CreatedAt, o.QuoteValidUntil, o.DeliveryStatus, o.DispatchedAt, o.PaymentStatus, o.PaymentUrl, o.Cancelled);

    public sealed record OrderResponse(
        string Id, string Mode, DeliveryAddress Recipient, IReadOnlyList<OrderLine> Items, IReadOnlyList<string> Unavailable,
        long GoodsTotal, long? DeliveryFee, long? Total, string Currency, DateTime CreatedAt, DateTime? QuoteValidUntil,
        string DeliveryStatus, DateTime? DispatchedAt, string PaymentStatus, string? PaymentUrl, bool Cancelled);

    private static Product[] ReadProducts(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("Configure the merchant catalog for provider mode.");
        var products = JsonSerializer.Deserialize<Product[]>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (products is not { Length: > 0 } || products.Any(p => p is null || string.IsNullOrWhiteSpace(p.Name) ||
            p.Name.Length > 120 || p.Unit is not ("g" or "ml" or "pc" or "tsp" or "tbsp") || p.PackAmount <= 0 ||
            p.Price is <= 0 or > 5000000 || string.IsNullOrWhiteSpace(p.Label) || p.Aliases?.Any(string.IsNullOrWhiteSpace) == true))
            throw new InvalidOperationException("Invalid merchant catalog.");
        return products;
    }
    private sealed record DemoPayment(bool Approve);
    private static readonly Product[] DemoProducts =
    [
        new("Мука", "g", 1000, 11500, "1 кг", ["мука пшеничная"]),
        new("Рис", "g", 500, 13900, "500 г", null),
        new("Курица", "g", 500, 27900, "500 г", ["куриное филе"]),
        new("Яйца", "pc", 10, 15500, "10 шт", ["яйцо", "яйцо куриное"]),
        new("Томаты", "g", 500, 17900, "500 г", ["помидор", "помидоры"]),
        new("Томаты", "pc", 1, 4900, "1 шт", ["помидор", "помидоры"]),
        new("Огурцы", "g", 500, 15900, "500 г", ["огурец"]),
        new("Макароны", "g", 450, 12900, "450 г", ["паста"]),
        new("Чеснок", "pc", 3, 8400, "3 зубчика", null),
        new("Молоко", "ml", 1000, 12400, "1 л", null),
        new("Овсяные хлопья", "g", 400, 11900, "400 г", null),
        new("Бананы", "pc", 1, 3900, "1 шт", ["банан"]),
        new("Творог", "g", 300, 18900, "300 г", null),
        new("Тыква", "g", 600, 14900, "600 г", null),
        new("Морковь", "pc", 1, 2400, "1 шт", null),
        new("Картофель", "g", 1000, 8900, "1 кг", null),
        new("Масло", "tbsp", 25, 12900, "375 мл", null),
        new("Розмарин", "tsp", 10, 8500, "10 ч. л.", null),
    ];
}
