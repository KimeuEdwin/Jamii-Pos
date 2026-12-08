namespace JamiiPos.Infrastructure.Checkout;

public sealed record ReceiptLineSnapshot(
    string ProductName,
    int Quantity,
    long UnitPriceKes,
    long DiscountKes,
    long LineTotalKes);

public sealed record ReceiptSnapshot(
    Guid SaleId,
    string ReceiptNumber,
    DateTimeOffset OccurredUtc,
    string CashierName,
    string ShopName,
    string ShopAddress,
    string ShopPhone,
    long SubtotalKes,
    long LineDiscountKes,
    long SaleDiscountKes,
    long TotalKes,
    string PaymentMethod,
    long CashReceivedKes,
    long ChangeKes,
    IReadOnlyList<ReceiptLineSnapshot> Lines);
