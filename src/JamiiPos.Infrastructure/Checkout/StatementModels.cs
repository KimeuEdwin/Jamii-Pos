namespace JamiiPos.Infrastructure.Checkout;

public sealed record BankAccountRecord(
    Guid BankAccountId,
    string AccountName,
    bool IsActive)
{
    public string StatusLabel => IsActive ? "Active" : "Inactive";
}

public sealed record CustomerRecord(
    Guid CustomerId,
    string Name,
    string Phone,
    string? Address,
    bool IsActive)
{
    public string DisplayName => $"{Name} · {Phone}";
}

public sealed record AccountStatementEntrySnapshot(
    DateOnly EntryDate,
    DateTimeOffset EnteredUtc,
    string DocumentNumber,
    string EntryType,
    string Description,
    long AmountKes,
    long BalanceEffectKes,
    long BalanceKes,
    string? Method,
    string? Reference,
    string EnteredByName)
{
    public long DebitKes => Math.Max(0, BalanceEffectKes);
    public long CreditKes => Math.Max(0, -BalanceEffectKes);
}

public sealed record AccountStatementSnapshot(
    string AccountName,
    string? Phone,
    DateOnly FromDate,
    DateOnly ToDate,
    long OpeningBalanceKes,
    long ClosingBalanceKes,
    IReadOnlyList<AccountStatementEntrySnapshot> Entries);

public sealed record ProductStatementEntrySnapshot(
    DateTimeOffset OccurredUtc,
    string Location,
    string MovementType,
    string Description,
    int QuantityDelta,
    int MainStoreBalance,
    int WarehouseBalance,
    string EnteredByName)
{
    public DateTime LocalTime => OccurredUtc.ToLocalTime().DateTime;

    public string MovementLabel => MovementType switch
    {
        "opening_balance" => "Opening balance",
        "sale" => "Sale",
        "return" => "Customer return",
        "supplier_receipt" => "Supplier receipt",
        "adjustment" => "Stock adjustment",
        "void" => "Sale void",
        "transfer_to_store" when Location == "Main Store" => "Transfer in from warehouse",
        "transfer_to_store" => "Transfer out to Main Store",
        _ => MovementType
    };
}

public sealed record ProductStatementSnapshot(
    Guid ProductId,
    string ProductName,
    DateOnly FromDate,
    DateOnly ToDate,
    int OpeningMainStoreQuantity,
    int OpeningWarehouseQuantity,
    int ClosingMainStoreQuantity,
    int ClosingWarehouseQuantity,
    IReadOnlyList<ProductStatementEntrySnapshot> Entries);
