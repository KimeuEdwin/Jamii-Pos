using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.Server.Services;

public interface ICentralPosService
{
    void CheckDatabase();
    bool HasUsers();
    PosUser? Authenticate(string displayName, string pin);
    PosUser? VerifyCredentials(string displayName, string pin);
    long GetManagerDiscountThresholdKes();
    IReadOnlyList<ProductLookupResult> SearchProducts(string query, int limit);
    IReadOnlyList<CatalogProduct> FindProducts(string? query, int limit);
    int GetStockQuantity(Guid productId);
    CompletedSale CompleteCashSale(PosUser cashier, CashSaleRequest request);
    ReceiptSnapshot? FindReceipt(string receiptNumber);
    SalesDocumentSnapshot CreateDocument(PosUser cashier, CreateSalesDocumentRequest request);
    IReadOnlyList<SalesDocumentSnapshot> FindDocuments(
        string? query,
        SalesDocumentType? type,
        int limit);
    SalesDocumentSnapshot? GetDocument(Guid documentId);
    SalesDocumentSnapshot RecordPayment(PosUser cashier, RecordInvoicePaymentRequest request);
    IReadOnlyList<CustomerRecord> FindCustomers(string? query, int limit);
    ShopSettings GetShopSettings();
}
