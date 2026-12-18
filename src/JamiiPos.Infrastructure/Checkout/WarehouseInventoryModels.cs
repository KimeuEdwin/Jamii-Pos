namespace JamiiPos.Infrastructure.Checkout;

public sealed record WarehouseProduct(
    Guid ProductId,
    string Name,
    string Category,
    string? Barcode,
    long PurchasePriceKes,
    long SellingPriceKes,
    int WarehouseQuantity,
    int MainStoreQuantity,
    int ReorderLevel,
    string? SupplierName);

public sealed record ReceiveWarehouseStockRequest(
    Guid ManagerUserId,
    Guid ProductId,
    int Quantity,
    string SupplierName,
    string? SupplierReference,
    long UnitCostKes);

public sealed record WarehouseReceiptResult(
    Guid ProductId,
    string ProductName,
    string SupplierName,
    int PreviousWarehouseQuantity,
    int NewWarehouseQuantity,
    long UnitCostKes,
    string? SupplierReference);

public sealed record TransferWarehouseStockRequest(
    Guid ManagerUserId,
    Guid ProductId,
    int Quantity,
    string? Reference);

public sealed record WarehouseTransferResult(
    Guid TransferId,
    Guid ProductId,
    string ProductName,
    int PreviousWarehouseQuantity,
    int NewWarehouseQuantity,
    int PreviousMainStoreQuantity,
    int NewMainStoreQuantity,
    string? Reference);

public sealed record WarehouseMovement(
    Guid MovementId,
    string ProductName,
    DateTimeOffset OccurredUtc,
    int QuantityDelta,
    string MovementType,
    string? SupplierName,
    string? Reference,
    string UserName);
