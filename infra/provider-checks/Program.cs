using System.Net;
using System.Text;
using System.Text.Json;
using RecipeFinder.Domain;
using RecipeFinder.Infrastructure;

var recipient = new DeliveryAddress("Иван", "+79000000000", "Москва, ул. Получателя, 1", null);
var now = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
var clock = new FixedTime(now);
var order = new DeliveryOrder(Ids.New(), Ids.New(), "provider-contract-test", "live", recipient,
    [new("Мука", 200, "g", 2, 11500, "1 кг")], [], 23000, now.UtcDateTime,
    DeliveryFee: 19900, QuoteValidUntil: now.AddMinutes(10).UtcDateTime, ClaimId: "test-claim", PaymentId: "test-payment");
if (args is ["yookassa-sandbox"])
{
    var secret = Environment.GetEnvironmentVariable("RECIPEFINDER_SANDBOX_SECRET");
    var shop = Environment.GetEnvironmentVariable("RECIPEFINDER_SANDBOX_SHOP");
    if (string.IsNullOrWhiteSpace(shop) || secret is null || !secret.StartsWith("test_", StringComparison.Ordinal))
        throw new InvalidOperationException("Set test shop and test key in RECIPEFINDER_SANDBOX_SHOP and RECIPEFINDER_SANDBOX_SECRET.");
    using var sandbox = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    var sandboxGateway = new YooKassaGateway(sandbox, new(shop, secret, "https://example.org/", true, null));
    var sandboxOrder = order with { PaymentId = null, Mode = "yookassa-test" };
    var created = await sandboxGateway.CreateAsync(sandboxOrder, default);
    Check(created.Status == "pending" && created.Url is not null && created.Amount == 42900 && created.OrderId == order.Id,
        "Official YooKassa sandbox accepts checkout and returns redirect URL");
    var status = await sandboxGateway.GetAsync(sandboxOrder with { PaymentId = created.Id }, default);
    Check(status.Id == created.Id && status.Status == "pending", "Official YooKassa sandbox returns payment status");
    return;
}
string Payment(bool test, string currency = "RUB", string url = "https://yookassa.ru/test") =>
    JsonSerializer.Serialize(new { id = "test-payment", status = "pending", test, amount = new { value = "429.00", currency },
        metadata = new { order_id = order.Id }, confirmation = new { confirmation_url = url } });

using var yoo = new HttpClient(new Stub(async message =>
{
    Check(message.RequestUri!.AbsoluteUri == "https://api.yookassa.ru/v3/payments", "Payment uses correct HTTPS endpoint");
    Check(message.Headers.Authorization?.Scheme == "Basic", "Merchant credentials travel only as server authorization");
    Check(message.Headers.GetValues("Idempotence-Key").Single() == order.Id, "Payment retries use order ID");
    using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync());
    var root = body.RootElement; var receipt = root.GetProperty("receipt").GetProperty("items");
    Check(root.GetProperty("amount").GetProperty("value").GetString() == "429.00"
        && receipt[0].GetProperty("quantity").GetString() == "2"
        && receipt[0].GetProperty("amount").GetProperty("value").GetString() == "115.00"
        && receipt[1].GetProperty("amount").GetProperty("value").GetString() == "199.00", "Receipt lines add up to the exact RUB total");
    Check(root.GetProperty("metadata").GetProperty("order_id").GetString() == order.Id
        && root.GetProperty("confirmation").GetProperty("type").GetString() == "redirect", "Provider response links back to the local order");
    return Json(Payment(true));
}));
var payment = await new YooKassaGateway(yoo, new("shop", "test-secret", "https://example.org/return", true, 1))
    .CreateAsync(order, default);
Check(payment.Amount == 42900 && payment.Status == "pending" && payment.OrderId == order.Id, "Payment response maps kopecks, state and order");
foreach (var payload in new[] { Payment(false), Payment(true, "USD"), Payment(true, url: "http://example.org"),
    Payment(true).Replace("\"pending\"", "\"succeeded\""), "{bad json" })
{
    using var handler = new HttpClient(new Stub(_ => Task.FromResult(Json(payload))));
    var gateway = new YooKassaGateway(handler, new("shop", "test-secret", "https://example.org/return", true, 1));
    await Reject(() => gateway.GetAsync(order, default), 502);
}
Console.WriteLine("PASS: Reject wrong payment mode, currency, insecure URL, unpaid success and invalid JSON");

string Offer(string status, string fee) =>
    JsonSerializer.Serialize(new { id = "test-claim", status, version = 7,
        pricing = new { currency = "RUB", offer = new { price_with_vat = fee, valid_until = now.AddMinutes(10) } } });
using var yandex = new HttpClient(new Stub(async message =>
{
    var uri = message.RequestUri!;
    Check(uri.Host == "b2b.taxi.yandex.net" && message.Headers.Authorization?.Scheme == "Bearer", "Yandex adapter uses HTTPS provider endpoint and bearer auth");
    using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync());
    if (uri.AbsolutePath.EndsWith("/create"))
    {
        var root = body.RootElement;
        Check(uri.Query == "?request_id=" + order.Id && !root.TryGetProperty("auto_accept", out _), "Quote uses stable request ID and never auto-dispatches");
        var points = root.GetProperty("route_points");
        Check(points[0].GetProperty("type").GetString() == "source" && points[1].GetProperty("address").GetProperty("fullname").GetString() == recipient.Address,
            "Yandex request matches pickup and recipient addresses");
    }
    if (uri.AbsolutePath.EndsWith("/accept"))
    {
        Check(uri.Query == "?claim_id=test-claim" && body.RootElement.GetProperty("version").GetInt64() == 7, "Confirm uses current claim version");
        return Json("""{"id":"test-claim","status":"accepted","version":7}""");
    }
    return Json(Offer("ready_for_approval", "199.00"));
}));
var delivery = new YandexDeliveryGateway(yandex, new("fake", new("Продавец", "+79000000001", "Москва, ул. Магазина, 2", null)), clock);
Check((await delivery.QuoteAsync(order, default)).Fee == 19900, "Delivery quote reads tax-inclusive amount and expiry");
Check((await delivery.DispatchAsync(order, default)).Status == "accepted", "Delivery confirms the same claim");
using var changed = new HttpClient(new Stub(message =>
    message.RequestUri!.AbsolutePath.EndsWith("/info") ? Task.FromResult(Json(Offer("ready_for_approval", "249.00")))
        : throw new Exception("Attempted to confirm a repriced offer.")));
await Reject(() => new YandexDeliveryGateway(changed, new("fake", recipient), clock).DispatchAsync(order, default), 409);
Console.WriteLine("PASS: Delivery refuses to confirm a changed quote");

static HttpResponseMessage Json(string payload) => new(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
}
static async Task Reject(Func<Task> action, int status)
{
    try { await action(); }
    catch (RuleException e) when (e.Status == status) { return; }
    throw new Exception("Expected provider error " + status);
}
sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
}
sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
