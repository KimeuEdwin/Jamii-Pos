namespace JamiiPos.Infrastructure.Checkout;

public enum CustomerInvoiceNoteType
{
    Credit,
    Debit
}

public sealed record CustomerReturnLineRequest(Guid InvoiceDocumentLineId, int Quantity);

public sealed record CreateCustomerInvoiceNoteRequest(
    Guid ManagerUserId,
    Guid InvoiceDocumentId,
    CustomerInvoiceNoteType Type,
    long AmountKes,
    string Reason,
    string? RefundMethod,
    IReadOnlyList<CustomerReturnLineRequest> ReturnedItems);

public sealed record CustomerInvoiceNoteLineSnapshot(
    string ProductName,
    int Quantity);

public sealed record CustomerInvoiceNoteSnapshot(
    Guid NoteId,
    string NoteNumber,
    Guid InvoiceDocumentId,
    string InvoiceNumber,
    CustomerInvoiceNoteType Type,
    DateTimeOffset CreatedUtc,
    string BusinessDate,
    string CustomerName,
    string CustomerPhone,
    string Reason,
    long AmountKes,
    long RefundAmountKes,
    string? RefundMethod,
    string CreatedByName,
    IReadOnlyList<CustomerInvoiceNoteLineSnapshot> ReturnedItems)
{
    public string TypeLabel => Type == CustomerInvoiceNoteType.Credit
        ? "Credit note"
        : "Debit note";
}

public sealed record SupplierAccountSnapshot(
    Guid SupplierId,
    string SupplierName,
    long BillsKes,
    long CreditNotesKes,
    long DebitNotesKes,
    long PaymentsKes,
    long BalanceKes);

public sealed record SupplierLedgerEntrySnapshot(
    DateOnly EntryDate,
    DateTimeOffset EnteredUtc,
    string DocumentNumber,
    string EntryType,
    string Description,
    string? Method,
    long AmountKes,
    long BalanceEffectKes,
    string? Reference,
    string EnteredByName);

public sealed record CreateSupplierBillRequest(
    Guid ManagerUserId,
    Guid SupplierId,
    string? SupplierInvoiceNumber,
    DateOnly BillDate,
    long AmountKes,
    Guid? PurchaseOrderId,
    string? Notes);

public sealed record RecordSupplierPaymentRequest(
    Guid ManagerUserId,
    Guid SupplierId,
    long AmountKes,
    string Method,
    string? Reference,
    string? Notes);

public enum SupplierAccountNoteType
{
    Credit,
    Debit
}

public sealed record CreateSupplierAccountNoteRequest(
    Guid ManagerUserId,
    Guid SupplierId,
    SupplierAccountNoteType Type,
    string? SupplierReference,
    DateOnly NoteDate,
    long AmountKes,
    string Reason,
    Guid? RelatedBillId,
    Guid? SupplierReturnId);
