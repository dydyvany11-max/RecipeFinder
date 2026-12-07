using System.Text.RegularExpressions;
using RecipeFinder.Domain;
namespace RecipeFinder.Services;

public sealed record CheckoutInput(string? Name, string? Phone, string? Address, string? Comment,
    int ShoppingVersion, string? RequestKey, bool AcceptPartial = false);
public sealed record Product(string Name, string Unit, decimal PackAmount, long Price, string Label, string[]? Aliases);
public sealed record CheckoutSettings(string Mode, IReadOnlyList<Product> Products);
public sealed record DeliveryQuote(string ClaimId, string Status, long? Fee, DateTime? ValidUntil);
public sealed record PaymentState(string Id, string Status, string? Url, long Amount, string OrderId);

public interface IOrderStore
{
    Task<DeliveryOrder?> GetAsync(string owner, string id, CancellationToken ct);
    Task<DeliveryOrder?> FindRequestAsync(string owner, string key, CancellationToken ct);
    Task<IReadOnlyList<DeliveryOrder>> ListAsync(string owner, CancellationToken ct);
    Task<DeliveryOrder> InsertAsync(DeliveryOrder order, CancellationToken ct);
    Task<bool> ReplaceAsync(DeliveryOrder order, CancellationToken ct);
}
public interface IPaymentGateway
{
    Task<PaymentState> CreateAsync(DeliveryOrder order, CancellationToken ct);
    Task<PaymentState> GetAsync(DeliveryOrder order, CancellationToken ct);
}
public interface IDeliveryGateway
{
    Task<DeliveryQuote> QuoteAsync(DeliveryOrder order, CancellationToken ct);
    Task<DeliveryQuote> GetAsync(DeliveryOrder order, CancellationToken ct);
    Task<DeliveryQuote> DispatchAsync(DeliveryOrder order, CancellationToken ct);
}

public sealed class CheckoutService(IOrderStore orders, IPersonalStore personal, CheckoutSettings settings,
    IPaymentGateway payments, IDeliveryGateway delivery, TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    public Task<IReadOnlyList<DeliveryOrder>> ListAsync(string owner, CancellationToken ct) => orders.ListAsync(owner, ct);
    public async Task<DeliveryOrder> GetAsync(string owner, string id, CancellationToken ct)
    {
        if (Ids.Valid(id) && await orders.GetAsync(owner, id, ct) is { } order) return order;
        throw new RuleException("Заказ не найден.", 404);
    }

    public async Task<DeliveryOrder> CreateAsync(string owner, CheckoutInput input, CancellationToken ct)
    {
        if (input.RequestKey is not { Length: >= 12 and <= 80 } key || !Regex.IsMatch(key, @"\A[A-Za-z0-9_-]+\z"))
            throw new RuleException("Укажите ключ попытки оформления.");
        if (await orders.FindRequestAsync(owner, key, ct) is { } existing) return existing;
        var recipient = Validate(input);
        var list = await personal.ShoppingAsync(owner, ct);
        if (list.Version != input.ShoppingVersion) throw new RuleException("Список покупок изменился. Откройте оформление заново.", 409);
        var (items, unavailable) = BuildBasket(list.Items);
        if (items.Count == 0) throw new RuleException("В списке нет доступных товаров. Добавьте продукты из каталога рецептов.");
        if (unavailable.Count > 0 && !input.AcceptPartial)
            throw new RuleException("Часть продуктов недоступна: " + string.Join(", ", unavailable.Take(8)) + ". Подтвердите частичный заказ.", 409);
        var subtotal = items.Sum(i => i.Total);
        if (subtotal > 5_000_000) throw new RuleException("Сумма продуктов превышает лимит заказа.");
        return await orders.InsertAsync(new(Ids.New(), owner, key, settings.Mode, recipient,
            items, unavailable, subtotal, Now), ct);
    }

    public async Task<DeliveryOrder> QuoteAsync(string owner, string id, CancellationToken ct)
    {
        var order = await GetAsync(owner, id, ct); EnsureActive(order);
        if (order.PaymentStartedAt is not null || order.DispatchedAt is not null) return order;
        if (order.DeliveryFee is not null) return order;
        var quote = order.ClaimId is null ? await delivery.QuoteAsync(order, ct) : await delivery.GetAsync(order, ct);
        return await SaveAsync(ApplyDelivery(order, quote, includePrice: true), ct);
    }

    public async Task<DeliveryOrder> PayAsync(string owner, string id, CancellationToken ct)
    {
        var order = await GetAsync(owner, id, ct);
        if (CanSwitchToSandbox(order))
            order = await SaveAsync(order with
            {
                Mode = "yookassa-test", PaymentStartedAt = null, PaymentId = null, PaymentUrl = null,
                PaymentStatus = "not_started", QuoteValidUntil = Now.AddMinutes(30)
            }, ct, strict: true);
        EnsureActive(order);
        if (order.PaymentId is not null) return await RefreshPaymentAsync(order, ct);
        if (order.DeliveryFee is null || order.DeliveryStatus != "ready_for_approval")
            throw new RuleException("Сначала рассчитайте доставку.", 409);
        if (order.PaymentStartedAt is null)
        {
            if (order.QuoteValidUntil is not { } valid || valid <= Now.AddSeconds(25))
                throw new RuleException("Расчёт доставки истёк. Отмените черновик и оформите заново.", 409);
            order = await SaveAsync(order with { PaymentStartedAt = Now, PaymentStatus = "starting" }, ct, strict: true);
        }
        if (order.PaymentStartedAt < Now.AddHours(-23))
            throw new RuleException("Проверьте платёж с продавцом. Срок безопасного повтора истёк.", 409);
        return await SaveAsync(ApplyPayment(order, await payments.CreateAsync(order, ct)), ct);
    }

    public async Task<DeliveryOrder> SyncAsync(string owner, string id, CancellationToken ct)
    {
        var order = await GetAsync(owner, id, ct);
        if (order.Cancelled || order.Mode != settings.Mode) return order;
        order = await RefreshPaymentAsync(order, ct);
        if (order.DispatchedAt is not null && !TerminalDelivery(order.DeliveryStatus) && order.ClaimId is not null)
            order = await SaveAsync(ApplyDelivery(order, await delivery.GetAsync(order, ct)), ct);
        return order;
    }

    public async Task<DeliveryOrder> DispatchAsync(string owner, string id, CancellationToken ct)
    {
        var order = await SyncAsync(owner, id, ct); EnsureActive(order);
        if (order.PaymentStatus != "succeeded" || order.ClaimId is null)
            throw new RuleException("Сначала оплатите заказ и обновите статус платежа.", 409);
        if (order.DispatchedAt is not null) return order;
        var current = await delivery.GetAsync(order, ct);
        if (current.Status is not "ready_for_approval" and not "new" and not "estimating")
        {
            // A retry can observe a claim already confirmed before the local write.
            if (IsDispatched(current.Status)) return await SaveAsync(ApplyDelivery(order, current) with { DispatchedAt = Now }, ct);
            return await SaveAsync(ApplyDelivery(order, current), ct);
        }
        if (current.Status != "ready_for_approval" || current.Fee != order.DeliveryFee || current.ValidUntil is not { } valid || valid <= Now)
            throw new RuleException("Предложение доставки изменилось или истекло. Свяжитесь с продавцом. Курьер ещё не вызван.", 409);
        var accepted = await delivery.DispatchAsync(order, ct);
        return await SaveAsync(ApplyDelivery(order, accepted) with { DispatchedAt = Now }, ct);
    }

    public async Task<DeliveryOrder> DemoPaymentAsync(string owner, string id, bool approve, CancellationToken ct)
    {
        var order = await GetAsync(owner, id, ct); EnsureActive(order);
        if (order.Mode != "demo") throw new RuleException("Тестовая оплата доступна только в учебном режиме.", 404);
        if (order.PaymentId is null || order.PaymentStatus != "pending")
            throw new RuleException("Сначала начните тестовую оплату.", 409);
        return await SaveAsync(order with { PaymentStatus = approve ? "succeeded" : "canceled" }, ct, strict: true);
    }

    public async Task<DeliveryOrder> CancelDraftAsync(string owner, string id, CancellationToken ct)
    {
        var order = await GetAsync(owner, id, ct);
        if (order.Cancelled) return order;
        if (order.PaymentStartedAt is not null && order.PaymentStatus != "canceled")
            throw new RuleException("Начатый или оплаченный заказ нельзя отменить как черновик.", 409);
        return await SaveAsync(order with { Cancelled = true }, ct, strict: true);
    }

    private async Task<DeliveryOrder> RefreshPaymentAsync(DeliveryOrder order, CancellationToken ct)
    {
        if (order.PaymentId is null || order.PaymentStatus is "succeeded" or "canceled") return order;
        var next = ApplyPayment(order, await payments.GetAsync(order, ct));
        return next == order ? order : await SaveAsync(next, ct);
    }

    private async Task<DeliveryOrder> SaveAsync(DeliveryOrder order, CancellationToken ct, bool strict = false)
    {
        if (await orders.ReplaceAsync(order, ct)) return order with { Revision = order.Revision + 1 };
        if (strict) throw new RuleException("Заказ изменился. Обновите его и повторите.", 409);
        return await GetAsync(order.UserId, order.Id, ct);
    }

    private void EnsureActive(DeliveryOrder order)
    {
        if (order.Cancelled) throw new RuleException("Черновик отменён.", 409);
        if (order.Mode != settings.Mode) throw new RuleException("Этот заказ оформлен в другом режиме. Операции с ним недоступны.", 409);
    }

    // Older unpaid demo orders have a simulated claim and a frozen total. Keep both when opening a sandbox payment.
    private bool CanSwitchToSandbox(DeliveryOrder order) =>
        settings.Mode == "yookassa-test" && order.Mode == "demo" && !order.Cancelled && order.DispatchedAt is null &&
        order.DeliveryStatus == "ready_for_approval" && order.ClaimId == order.Id && order.DeliveryFee is not null &&
        (order.PaymentStatus is "not_started" or "starting" or "pending") &&
        (order.PaymentId is null || order.PaymentId == order.Id) && order.PaymentUrl is null;

    private static DeliveryOrder ApplyPayment(DeliveryOrder order, PaymentState payment)
    {
        if (payment.OrderId != order.Id || payment.Amount != order.GoodsTotal + order.DeliveryFee ||
            (order.PaymentId is not null && payment.Id != order.PaymentId))
            throw new RuleException("Сумма или номер платежа не совпали с заказом. Проверьте платёж с продавцом.", 502);
        return order with { PaymentId = payment.Id, PaymentStatus = payment.Status, PaymentUrl = payment.Status == "pending" ? payment.Url : null };
    }

    private static DeliveryOrder ApplyDelivery(DeliveryOrder order, DeliveryQuote quote, bool includePrice = false)
    {
        if (order.ClaimId is not null && order.ClaimId != quote.ClaimId)
            throw new RuleException("Служба доставки вернула другой номер заявки.", 502);
        return order with { ClaimId = quote.ClaimId, DeliveryStatus = quote.Status,
            DeliveryFee = includePrice ? quote.Fee : order.DeliveryFee,
            QuoteValidUntil = includePrice ? quote.ValidUntil : order.QuoteValidUntil };
    }

    public static bool IsDispatched(string status) => status is "accepted" or "performer_lookup" or "performer_draft" or "performer_found"
        or "pickup_arrived" or "ready_for_pickup_confirmation" or "pickuped" or "delivery_arrived" or "ready_for_delivery_confirmation"
        or "delivered" or "delivered_finish" or "returning" or "return_arrived" or "ready_for_return_confirmation" or "returned" or "returned_finish";
    private static bool TerminalDelivery(string status) => status is "delivered_finish" or "returned_finish" or "estimating_failed"
        or "failed" or "performer_not_found" || status.StartsWith("cancelled", StringComparison.Ordinal);

    private (IReadOnlyList<OrderLine>, IReadOnlyList<string>) BuildBasket(IReadOnlyList<ShoppingItem> shopping)
    {
        var lines = new Dictionary<Product, decimal>();
        var unavailable = new HashSet<string>();
        foreach (var item in shopping.Where(i => !i.Checked))
        {
            var name = Normalize(item.Name);
            var (amount, unit) = item.Unit switch { "kg" => (item.Amount * 1000, "g"), "l" => (item.Amount * 1000, "ml"), _ => (item.Amount, item.Unit) };
            var product = settings.Products.FirstOrDefault(p => p.Unit == unit &&
                (Normalize(p.Name) == name || p.Aliases?.Any(a => Normalize(a) == name) == true));
            if (product is null || amount <= 0) { unavailable.Add(item.Name); continue; }
            lines[product] = lines.GetValueOrDefault(product) + amount;
        }
        var result = lines.Select(kv => new OrderLine(kv.Key.Name, kv.Value, kv.Key.Unit,
            (int)decimal.Min(101, decimal.Ceiling(kv.Value / kv.Key.PackAmount)), kv.Key.Price, kv.Key.Label)).ToArray();
        if (result.Any(i => i.Packs > 100)) throw new RuleException("Лимит на товар — 100 упаковок за заказ.");
        return (result, unavailable.ToArray());
    }

    private static string Normalize(string value) => Regex.Replace(value.Trim().ToLowerInvariant().Replace('ё', 'е'), @"\s+", " ");
    private static DeliveryAddress Validate(CheckoutInput input)
    {
        var name = input.Name?.Trim(); var address = input.Address?.Trim(); var comment = input.Comment?.Trim();
        if (name is not { Length: >= 2 and <= 80 } || address is not { Length: >= 8 and <= 250 } || comment?.Length > 200 ||
            (name + address + comment).Any(char.IsControl))
            throw new RuleException("Укажите имя и полный адрес доставки. Комментарий — до 200 символов.");
        var phone = Regex.Replace(input.Phone ?? "", @"[\s()\-]", "");
        if (Regex.IsMatch(phone, @"\A8[0-9]{10}\z")) phone = "+7" + phone[1..];
        if (!Regex.IsMatch(phone, @"\A\+7[0-9]{10}\z")) throw new RuleException("Укажите российский номер телефона в формате +7.");
        return new(name, phone, address, comment);
    }
}
