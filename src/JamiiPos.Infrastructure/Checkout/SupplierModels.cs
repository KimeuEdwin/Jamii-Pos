namespace JamiiPos.Infrastructure.Checkout;

public sealed record SupplierRecord(
    Guid SupplierId,
    string Name,
    string? ContactName,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes);

public sealed record SaveSupplierRequest(
    Guid ManagerUserId,
    Guid? SupplierId,
    string Name,
    string? ContactName,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes);

public sealed record PurchaseOrderLineRequest(
    Guid ProductId,
    int Quantity,
    long UnitCostKes);

public sealed record SavePurchaseOrderDraftRequest(
    Guid ManagerUserId,
    Guid? PurchaseOrderId,
    Guid SupplierId,
    DateOnly? ExpectedDeliveryDate,
    string? Notes,
    IReadOnlyList<PurchaseOrderLineRequest> Lines);

public sealed record PurchaseOrderLineSnapshot(
    Guid PurchaseOrderLineId,
    Guid ProductId,
    string ProductName,
    int OrderedQuantity,
    int ReceivedQuantity,
    long UnitCostKes)
{
    public int OutstandingQuantity => OrderedQuantity - ReceivedQuantity;
    public long LineTotalKes => checked((long)OrderedQuantity * UnitCostKes);
}

public sealed record PurchaseOrderSnapshot(
    Guid PurchaseOrderId,
    string OrderNumber,
    Guid SupplierId,
    string SupplierName,
    string? SupplierContact,
    string? SupplierPhone,
    string? SupplierEmail,
    string? SupplierAddress,
    DateTimeOffset CreatedUtc,
    DateOnly? ExpectedDeliveryDate,
    string Status,
    string? Notes,
    string CreatedByName,
    IReadOnlyList<PurchaseOrderLineSnapshot> Lines)
{
    public long TotalKes => Lines.Aggregate(
        0L,
        (total, line) => checked(total + line.LineTotalKes));

    public string StatusLabel => Status switch
    {
        "draft" => "Draft",
        "ordered" => "Ordered",
        "partially_received" => "Partially received",
        "received" => "Received",
        "cancelled" => "Cancelled",
        _ => Status
    };
}

public sealed record ReceivePurchaseOrderLineRequest(
    Guid PurchaseOrderLineId,
    int Quantity);

public sealed record ReceivePurchaseOrderRequest(
    Guid ManagerUserId,
    Guid PurchaseOrderId,
    string? SupplierReference,
    IReadOnlyList<ReceivePurchaseOrderLineRequest> Lines);

public sealed record PurchaseOrderReceiptResult(
    Guid PurchaseOrderId,
    string OrderNumber,
    string ReceiptNumber,
    string Status,
    IReadOnlyList<WarehouseReceiptResult> ReceivedLines);

public sealed record SupplierReturnLineRequest(
    Guid ProductId,
    int Quantity);

public sealed record CreateSupplierReturnRequest(
    Guid ManagerUserId,
    Guid SupplierId,
    string Reason,
    string? SupplierReference,
    string? Notes,
    IReadOnlyList<SupplierReturnLineRequest> Lines);

public sealed record SupplierReturnLineSnapshot(
    Guid SupplierReturnLineId,
    Guid ProductId,
    string ProductName,
    int Quantity,
    long UnitCostKes)
{
    public long LineTotalKes => checked((long)Quantity * UnitCostKes);
}

public sealed record SupplierReturnSnapshot(
    Guid SupplierReturnId,
    string ReturnNumber,
    Guid SupplierId,
    string SupplierName,
    string? SupplierPhone,
    string? SupplierAddress,
    DateTimeOffset CreatedUtc,
    string Status,
    string Reason,
    string? SupplierReference,
    string? Notes,
    string CreatedByName,
    string? PostedByName,
    DateTimeOffset? PostedUtc,
    IReadOnlyList<SupplierReturnLineSnapshot> Lines)
{
    public long TotalKes => Lines.Aggregate(
        0L,
        (total, line) => checked(total + line.LineTotalKes));

    public string StatusLabel => Status switch
    {
        "draft" => "Draft",
        "posted" => "Posted",
        "cancelled" => "Cancelled",
        _ => Status
    };
}
