namespace RecipeFinder.Domain;

public sealed record DeliveryAddress(string Name, string Phone, string Address, string? Comment);
public sealed record OrderLine(string Name, decimal Amount, string Unit, int Packs, long PackPrice, string PackLabel)
{
    public long Total => Packs * PackPrice;
}

public sealed record DeliveryOrder(
    string Id, string UserId, string RequestKey, string Mode, DeliveryAddress Recipient,
    IReadOnlyList<OrderLine> Items, IReadOnlyList<string> Unavailable, long GoodsTotal, DateTime CreatedAt,
    int Revision = 0, long? DeliveryFee = null, DateTime? QuoteValidUntil = null,
    string? ClaimId = null, string DeliveryStatus = "draft", DateTime? DispatchedAt = null,
    DateTime? PaymentStartedAt = null, string? PaymentId = null, string? PaymentUrl = null,
    string PaymentStatus = "not_started", bool Cancelled = false);
