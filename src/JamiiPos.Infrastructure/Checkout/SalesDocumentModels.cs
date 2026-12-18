namespace JamiiPos.Infrastructure.Checkout;

public enum SalesDocumentType
{
    Quotation,
    ProformaInvoice,
    Invoice
}

public sealed record SalesDocumentLineRequest(
    Guid ProductId,
    int Quantity,
    long DiscountKes);

public sealed record CreateSalesDocumentRequest(
    Guid UserId,
    SalesDocumentType Type,
    string CustomerName,
    string CustomerPhone,
    string? CustomerAddress,
    DateOnly? DueDate,
    string? Notes,
    IReadOnlyList<SalesDocumentLineRequest> Lines,
    long SaleDiscountKes,
    long InitialPaymentKes,
    string? InitialPaymentMethod,
    Guid? ManagerApproverUserId = null,
    string? ManagerApproverPin = null,
    Guid? CustomerId = null);

public sealed record RecordInvoicePaymentRequest(
    Guid UserId,
    Guid DocumentId,
    long AmountKes,
    string Method,
    string? Reference);

public sealed record SalesDocumentLineSnapshot(
    Guid DocumentLineId,
    Guid ProductId,
    string ProductName,
    int Quantity,
    long UnitPriceKes,
    long DiscountKes,
    long LineTotalKes);

public sealed record SalesDocumentPaymentSnapshot(
    DateTimeOffset OccurredUtc,
    string UserName,
    string Method,
    string Direction,
    long AmountKes,
    string? Reference);

public sealed record SalesDocumentSnapshot(
    Guid DocumentId,
    Guid? SaleId,
    string DocumentNumber,
    SalesDocumentType Type,
    string Status,
    DateTimeOffset CreatedUtc,
    string BusinessDate,
    string CreatedByName,
    string CustomerName,
    string CustomerPhone,
    string? CustomerAddress,
    DateOnly? DueDate,
    string? Notes,
    long SubtotalKes,
    long LineDiscountKes,
    long SaleDiscountKes,
    long TotalKes,
    long PaidKes,
    long CreditNotesKes,
    long DebitNotesKes,
    long BalanceKes,
    IReadOnlyList<SalesDocumentLineSnapshot> Lines,
    IReadOnlyList<SalesDocumentPaymentSnapshot> Payments)
{
    public string TypeLabel => Type switch
    {
        SalesDocumentType.Quotation => "Quotation",
        SalesDocumentType.ProformaInvoice => "Proforma invoice",
        SalesDocumentType.Invoice => "Final invoice",
        _ => throw new ArgumentOutOfRangeException(nameof(Type))
    };

    public string StatusLabel => Status switch
    {
        "issued" => "Issued",
        "corrected" => "Corrected",
        _ => throw new ArgumentOutOfRangeException(nameof(Status))
    };
}
