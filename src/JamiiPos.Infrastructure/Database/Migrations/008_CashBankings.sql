CREATE TABLE CashBankingSequences (
    BusinessYear TEXT NOT NULL PRIMARY KEY,
    LastSequence INTEGER NOT NULL CHECK (LastSequence > 0)
);

CREATE TABLE CashBankings (
    BankingId TEXT NOT NULL PRIMARY KEY,
    BankingNumber TEXT NOT NULL UNIQUE,
    BankingDate TEXT NOT NULL,
    EnteredUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    BankAccountLabel TEXT NOT NULL CHECK (length(trim(BankAccountLabel)) > 0),
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    DepositReference TEXT,
    Notes TEXT,
    RecordedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE INDEX IX_CashBankings_BankingDate
    ON CashBankings(BankingDate, EnteredUtc);
