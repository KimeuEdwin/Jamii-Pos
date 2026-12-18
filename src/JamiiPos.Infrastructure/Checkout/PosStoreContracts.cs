namespace JamiiPos.Infrastructure.Checkout;

public interface IPosStore
{
    bool HasUsers();
    long GetManagerDiscountThresholdKes();
    PosUser CreateInitialManager(string displayName, string pin);
    PosUser CreateUser(Guid managerUserId, string displayName, string pin, PosUserRole role);
    PosUser? Authenticate(string displayName, string pin);
    PosUser? VerifyCredentials(string displayName, string pin);
    IReadOnlyList<ProductLookupResult> SearchProducts(string query, int limit = 30);
    ReceiptSnapshot? FindReceipt(string receiptNumber);
    CompletedSale CompleteCashSale(CashSaleRequest request);
    int GetStockQuantity(Guid productId);
}

public interface IProductCatalogStore
{
    IReadOnlyList<CatalogProduct> FindProducts(string? query = null, int limit = 250);
    IReadOnlyList<CatalogProduct> FindLowStockProducts(int limit = 1000);
    CatalogProduct SaveProduct(SaveProductRequest request);
}

public interface ISalesDocumentStore
{
    SalesDocumentSnapshot Create(CreateSalesDocumentRequest request);
    IReadOnlyList<SalesDocumentSnapshot> FindDocuments(
        string? query = null,
        SalesDocumentType? type = null,
        int limit = 500);
    SalesDocumentSnapshot? GetDocument(Guid documentId);
    SalesDocumentSnapshot RecordPayment(RecordInvoicePaymentRequest request);
}

public interface IShopSettingsStore
{
    ShopSettings GetSettings();
    void SaveSettings(Guid managerUserId, ShopSettings settings);
}
