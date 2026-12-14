namespace JamiiPos.Infrastructure.Checkout;

public enum SaleCorrectionType
{
    Void,
    Return
}

public sealed record SaleCorrectionRequest(
    Guid ManagerUserId,
    string ReceiptNumber,
    SaleCorrectionType Type,
    string Reason);

public sealed record SaleCorrectionResult(
    Guid CorrectionSaleId,
    string CorrectionReceiptNumber,
    string OriginalReceiptNumber,
    SaleCorrectionType Type,
    long RefundedCashKes,
    int RestockedItemCount);
