namespace JamiiPos.Infrastructure.Checkout;

public sealed record CreateCashBankingRequest(
    Guid ManagerUserId,
    DateOnly BankingDate,
    string BankAccountLabel,
    long AmountKes,
    string? DepositReference,
    string? Notes,
    Guid? BankAccountId = null);

public sealed record CashBankingSnapshot(
    Guid BankingId,
    string BankingNumber,
    DateOnly BankingDate,
    DateTimeOffset EnteredUtc,
    string BankAccountLabel,
    long AmountKes,
    string? DepositReference,
    string? Notes,
    string RecordedByName);
