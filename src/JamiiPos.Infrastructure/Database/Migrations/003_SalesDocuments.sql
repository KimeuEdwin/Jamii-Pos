ALTER TABLE Payments
    ADD COLUMN OccurredUtc TEXT NOT NULL DEFAULT '';

ALTER TABLE Payments
    ADD COLUMN BusinessDate TEXT NOT NULL DEFAULT '';

ALTER TABLE Payments
    ADD COLUMN UserId TEXT REFERENCES Users(UserId);

ALTER TABLE Payments
    ADD COLUMN Reference TEXT;

UPDATE Payments
SET OccurredUtc = (
        SELECT OccurredUtc FROM Sales WHERE Sales.SaleId = Payments.SaleId
    ),
    BusinessDate = (
        SELECT BusinessDate FROM Sales WHERE Sales.SaleId = Payments.SaleId
    ),
    UserId = (
        SELECT UserId FROM Sales WHERE Sales.SaleId = Payments.SaleId
    )
WHERE OccurredUtc = '' OR BusinessDate = '' OR UserId IS NULL;

CREATE INDEX IX_Payments_BusinessDate ON Payments(BusinessDate);

CREATE TABLE SalesDocuments (
    DocumentId TEXT NOT NULL PRIMARY KEY,
    DocumentNumber TEXT NOT NULL UNIQUE,
    DocumentType TEXT NOT NULL CHECK (
        DocumentType IN ('quotation', 'proforma_invoice', 'invoice')
    ),
    Status TEXT NOT NULL DEFAULT 'issued' CHECK (Status IN ('issued', 'corrected')),
    CreatedUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId),
    CustomerName TEXT NOT NULL CHECK (length(trim(CustomerName)) > 0),
    CustomerPhone TEXT NOT NULL CHECK (length(trim(CustomerPhone)) > 0),
    CustomerAddress TEXT,
    DueDate TEXT,
    Notes TEXT,
    SubtotalKes INTEGER NOT NULL CHECK (SubtotalKes >= 0),
    LineDiscountKes INTEGER NOT NULL CHECK (LineDiscountKes >= 0),
    SaleDiscountKes INTEGER NOT NULL CHECK (SaleDiscountKes >= 0),
    TotalKes INTEGER NOT NULL CHECK (TotalKes >= 0),
    SaleId TEXT UNIQUE REFERENCES Sales(SaleId),
    CHECK (
        (DocumentType = 'invoice' AND SaleId IS NOT NULL AND TotalKes > 0)
        OR
        (DocumentType IN ('quotation', 'proforma_invoice') AND SaleId IS NULL)
    )
);

CREATE INDEX IX_SalesDocuments_CreatedUtc ON SalesDocuments(CreatedUtc);
CREATE INDEX IX_SalesDocuments_Customer ON SalesDocuments(CustomerName COLLATE NOCASE);
CREATE INDEX IX_SalesDocuments_SaleId ON SalesDocuments(SaleId);

CREATE TABLE SalesDocumentSequences (
    DocumentType TEXT NOT NULL CHECK (
        DocumentType IN ('quotation', 'proforma_invoice', 'invoice')
    ),
    BusinessYear TEXT NOT NULL,
    LastSequence INTEGER NOT NULL CHECK (LastSequence > 0),
    PRIMARY KEY (DocumentType, BusinessYear)
);

CREATE TABLE SalesDocumentLines (
    DocumentLineId TEXT NOT NULL PRIMARY KEY,
    DocumentId TEXT NOT NULL REFERENCES SalesDocuments(DocumentId),
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    ProductNameSnapshot TEXT NOT NULL,
    Quantity INTEGER NOT NULL CHECK (Quantity > 0),
    UnitPriceKes INTEGER NOT NULL CHECK (UnitPriceKes >= 0),
    DiscountKes INTEGER NOT NULL CHECK (DiscountKes >= 0),
    LineTotalKes INTEGER NOT NULL CHECK (LineTotalKes >= 0)
);

CREATE INDEX IX_SalesDocumentLines_DocumentId
    ON SalesDocumentLines(DocumentId);
