CREATE TABLE BankAccounts (
    BankAccountId TEXT NOT NULL PRIMARY KEY,
    AccountName TEXT NOT NULL COLLATE NOCASE UNIQUE
        CHECK (length(trim(AccountName)) > 0),
    IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0, 1)),
    CreatedUtc TEXT NOT NULL,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

INSERT INTO BankAccounts (
    BankAccountId, AccountName, IsActive, CreatedUtc, CreatedByUserId
)
SELECT lower(hex(randomblob(16))), MIN(trim(BankAccountLabel)), 1,
    MIN(EnteredUtc), MIN(RecordedByUserId)
FROM CashBankings
GROUP BY trim(BankAccountLabel) COLLATE NOCASE;

ALTER TABLE CashBankings
    ADD COLUMN BankAccountId TEXT REFERENCES BankAccounts(BankAccountId);

UPDATE CashBankings
SET BankAccountId = (
    SELECT BankAccountId
    FROM BankAccounts
    WHERE AccountName = trim(CashBankings.BankAccountLabel) COLLATE NOCASE
);

CREATE TABLE Customers (
    CustomerId TEXT NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL CHECK (length(trim(Name)) > 0),
    Phone TEXT NOT NULL CHECK (length(trim(Phone)) > 0),
    Address TEXT,
    IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0, 1)),
    CreatedUtc TEXT NOT NULL,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE UNIQUE INDEX UX_Customers_NamePhone
    ON Customers(Name COLLATE NOCASE, Phone COLLATE NOCASE);
CREATE INDEX IX_Customers_Name ON Customers(Name COLLATE NOCASE);
CREATE INDEX IX_Customers_Phone ON Customers(Phone COLLATE NOCASE);

INSERT INTO Customers (
    CustomerId, Name, Phone, Address, IsActive, CreatedUtc, CreatedByUserId
)
SELECT lower(hex(randomblob(16))), MIN(trim(CustomerName)), MIN(trim(CustomerPhone)),
    MAX(CustomerAddress), 1, MIN(CreatedUtc), MIN(CreatedByUserId)
FROM SalesDocuments
GROUP BY trim(CustomerName) COLLATE NOCASE, trim(CustomerPhone) COLLATE NOCASE;

ALTER TABLE SalesDocuments
    ADD COLUMN CustomerId TEXT REFERENCES Customers(CustomerId);

UPDATE SalesDocuments
SET CustomerId = (
    SELECT CustomerId
    FROM Customers
    WHERE Name = trim(SalesDocuments.CustomerName) COLLATE NOCASE
        AND Phone = trim(SalesDocuments.CustomerPhone) COLLATE NOCASE
);

CREATE INDEX IX_SalesDocuments_CustomerId
    ON SalesDocuments(CustomerId, BusinessDate);
