namespace JamiiPos.Infrastructure.Checkout;

public sealed record CategorySalesSummary(string Category, long SalesKes);

public sealed record TopSellingItemSummary(
    Guid ProductId,
    string ProductName,
    int Quantity,
    long SalesKes);

public sealed record DailySalesReport(
    string BusinessDate,
    long GrossSalesKes,
    long LineDiscountKes,
    long SaleDiscountKes,
    long CustomerCreditNotesKes,
    long CustomerDebitNotesKes,
    long NetSalesKes,
    int SaleCount,
    long CashExpectedKes,
    IReadOnlyList<CategorySalesSummary> SalesByCategory,
    IReadOnlyList<TopSellingItemSummary> TopSellingItems,
    CashClosingSnapshot? Closing);

public sealed record CashClosingSnapshot(
    string BusinessDate,
    long OpeningFloatKes,
    long ExpectedCashKes,
    long CountedCashKes,
    long DifferenceKes,
    DateTimeOffset ClosedUtc,
    string ClosedByName);
