using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;

namespace JamiiPos.Server.Services;

public sealed class CentralPosService(
    SqliteDatabase database,
    PosStore posStore,
    ProductCatalogStore productCatalogStore,
    SalesDocumentStore salesDocumentStore,
    CustomerDirectoryStore customerDirectoryStore,
    ShopSettingsStore shopSettingsStore) : ICentralPosService
{
    public void CheckDatabase() => _ = database.GetProductCount();

    public bool HasUsers() => posStore.HasUsers();

    public PosUser? Authenticate(string displayName, string pin) =>
        posStore.Authenticate(displayName, pin);

    public PosUser? VerifyCredentials(string displayName, string pin) =>
        posStore.VerifyCredentials(displayName, pin);

    public long GetManagerDiscountThresholdKes() =>
        posStore.GetManagerDiscountThresholdKes();

    public IReadOnlyList<ProductLookupResult> SearchProducts(string query, int limit) =>
        posStore.SearchProducts(query, limit);

    public IReadOnlyList<CatalogProduct> FindProducts(string? query, int limit) =>
        productCatalogStore.FindProducts(query, limit);

    public int GetStockQuantity(Guid productId) =>
        posStore.GetStockQuantity(productId);

    public CompletedSale CompleteCashSale(PosUser cashier, CashSaleRequest request) =>
        posStore.CompleteCashSale(request with { CashierUserId = cashier.UserId });

    public ReceiptSnapshot? FindReceipt(string receiptNumber) =>
        posStore.FindReceipt(receiptNumber);

    public SalesDocumentSnapshot CreateDocument(
        PosUser cashier,
        CreateSalesDocumentRequest request) =>
        salesDocumentStore.Create(request with { UserId = cashier.UserId });

    public IReadOnlyList<SalesDocumentSnapshot> FindDocuments(
        string? query,
        SalesDocumentType? type,
        int limit) =>
        salesDocumentStore.FindDocuments(query, type, limit);

    public SalesDocumentSnapshot? GetDocument(Guid documentId) =>
        salesDocumentStore.GetDocument(documentId);

    public SalesDocumentSnapshot RecordPayment(
        PosUser cashier,
        RecordInvoicePaymentRequest request) =>
        salesDocumentStore.RecordPayment(request with { UserId = cashier.UserId });

    public IReadOnlyList<CustomerRecord> FindCustomers(string? query, int limit) =>
        customerDirectoryStore.Find(query, limit);

    public ShopSettings GetShopSettings() =>
        shopSettingsStore.GetSettings();
}
