namespace JamiiPos.Infrastructure.Checkout;

public enum PosUserRole
{
    Cashier,
    Manager
}

public sealed record PosUser(Guid UserId, string DisplayName, PosUserRole Role);

public sealed record ProductLookupResult(
    Guid ProductId,
    string Name,
    string Category,
    string? Barcode,
    long SellingPriceKes,
    int StockQuantity,
    bool TracksStock);

public sealed record CheckoutLineRequest(Guid ProductId, int Quantity, long DiscountKes = 0);

public sealed record CashSaleRequest(
    Guid CashierUserId,
    IReadOnlyList<CheckoutLineRequest> Lines,
    long SaleDiscountKes,
    long CashTenderedKes,
    Guid? ManagerApproverUserId = null,
    string? ManagerApproverPin = null,
    Guid? RequestId = null);

public sealed record CompletedSale(
    Guid SaleId,
    string ReceiptNumber,
    long SubtotalKes,
    long LineDiscountKes,
    long SaleDiscountKes,
    long TotalKes,
    long CashTenderedKes,
    long ChangeKes);
