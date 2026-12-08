namespace JamiiPos.Infrastructure.Checkout;

public sealed record CatalogProduct(
    Guid ProductId,
    string Name,
    string Category,
    string? Barcode,
    long PurchasePriceKes,
    long SellingPriceKes,
    int StockQuantity,
    int ReorderLevel,
    bool TracksStock,
    string? SupplierName);

public sealed record SaveProductRequest(
    Guid? ProductId,
    string Name,
    string Category,
    string? Barcode,
    long PurchasePriceKes,
    long SellingPriceKes,
    int ReorderLevel,
    bool TracksStock,
    string? SupplierName,
    int? OpeningStockQuantity);
