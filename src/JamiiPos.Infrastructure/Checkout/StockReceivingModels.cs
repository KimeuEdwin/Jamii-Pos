namespace JamiiPos.Infrastructure.Checkout;

public sealed record ReceiveStockRequest(
    Guid ManagerUserId,
    Guid ProductId,
    int Quantity,
    string SupplierName,
    string? SupplierReference,
    long UnitCostKes);

public sealed record StockReceiptResult(
    Guid ProductId,
    string ProductName,
    string SupplierName,
    int PreviousStock,
    int NewStock,
    long UnitCostKes,
    string? SupplierReference);
