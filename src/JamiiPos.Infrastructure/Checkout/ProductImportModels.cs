namespace JamiiPos.Infrastructure.Checkout;

public sealed record ProductImportRow(
    int RowNumber,
    Guid? ProductId,
    string Name,
    string Category,
    string? Barcode,
    long PurchasePriceKes,
    long SellingPriceKes,
    int StockQuantity,
    int ReorderLevel,
    bool TracksStock,
    string? SupplierName,
    string? Error);

public sealed record ProductImportPreview(
    string FileName,
    IReadOnlyList<ProductImportRow> Rows,
    int ValidRowCount,
    int ErrorRowCount);

public sealed record ProductImportResult(int AddedCount, int UpdatedCount, int ErrorCount);
