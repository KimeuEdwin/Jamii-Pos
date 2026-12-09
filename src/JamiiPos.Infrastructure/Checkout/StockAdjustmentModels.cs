namespace JamiiPos.Infrastructure.Checkout;

public enum StockAdjustmentType
{
    Damaged,
    Lost,
    StockCountCorrection,
    Other
}

public sealed record AdjustStockRequest(
    Guid ManagerUserId,
    Guid ProductId,
    int QuantityDelta,
    StockAdjustmentType Type,
    string Reason);

public sealed record StockAdjustmentResult(
    Guid ProductId,
    string ProductName,
    int PreviousStock,
    int NewStock,
    int QuantityDelta,
    string Reason);
