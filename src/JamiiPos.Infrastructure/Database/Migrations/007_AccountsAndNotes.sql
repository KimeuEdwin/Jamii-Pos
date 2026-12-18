CREATE TABLE AccountDocumentSequences (
    DocumentType TEXT NOT NULL CHECK (DocumentType IN (
        'customer_credit_note', 'customer_debit_note',
        'supplier_bill', 'supplier_payment',
        'supplier_credit_note', 'supplier_debit_note'
    )),
    BusinessYear TEXT NOT NULL,
    LastSequence INTEGER NOT NULL CHECK (LastSequence > 0),
    PRIMARY KEY (DocumentType, BusinessYear)
);

CREATE TABLE CustomerInvoiceNotes (
    NoteId TEXT NOT NULL PRIMARY KEY,
    NoteNumber TEXT NOT NULL UNIQUE,
    InvoiceDocumentId TEXT NOT NULL REFERENCES SalesDocuments(DocumentId),
    NoteType TEXT NOT NULL CHECK (NoteType IN ('credit', 'debit')),
    CreatedUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    Reason TEXT NOT NULL CHECK (length(trim(Reason)) > 0),
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    RefundAmountKes INTEGER NOT NULL DEFAULT 0 CHECK (
        RefundAmountKes >= 0 AND RefundAmountKes <= AmountKes
    ),
    RefundMethod TEXT CHECK (RefundMethod IN ('cash', 'M-Pesa', 'other')),
    RefundPaymentId TEXT UNIQUE REFERENCES Payments(PaymentId),
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId),
    CHECK (
        (RefundAmountKes = 0 AND RefundMethod IS NULL AND RefundPaymentId IS NULL)
        OR
        (RefundAmountKes > 0 AND RefundMethod IS NOT NULL AND RefundPaymentId IS NOT NULL)
    ),
    CHECK (NoteType = 'credit' OR RefundAmountKes = 0)
);

CREATE INDEX IX_CustomerInvoiceNotes_InvoiceDate
    ON CustomerInvoiceNotes(InvoiceDocumentId, CreatedUtc);
CREATE INDEX IX_CustomerInvoiceNotes_BusinessDate
    ON CustomerInvoiceNotes(BusinessDate);

CREATE TABLE CustomerInvoiceNoteLines (
    NoteLineId TEXT NOT NULL PRIMARY KEY,
    NoteId TEXT NOT NULL REFERENCES CustomerInvoiceNotes(NoteId),
    InvoiceDocumentLineId TEXT NOT NULL REFERENCES SalesDocumentLines(DocumentLineId),
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    ProductNameSnapshot TEXT NOT NULL,
    Quantity INTEGER NOT NULL CHECK (Quantity > 0),
    UNIQUE (NoteId, InvoiceDocumentLineId)
);

CREATE INDEX IX_CustomerInvoiceNoteLines_InvoiceLine
    ON CustomerInvoiceNoteLines(InvoiceDocumentLineId);

CREATE TABLE SupplierBills (
    BillId TEXT NOT NULL PRIMARY KEY,
    BillNumber TEXT NOT NULL UNIQUE,
    SupplierId TEXT NOT NULL REFERENCES Suppliers(SupplierId),
    SupplierNameSnapshot TEXT NOT NULL,
    SupplierInvoiceNumber TEXT,
    BillDate TEXT NOT NULL,
    EnteredUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    PurchaseOrderId TEXT REFERENCES PurchaseOrders(PurchaseOrderId),
    Notes TEXT,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE UNIQUE INDEX UX_SupplierBills_SupplierInvoiceNumber
    ON SupplierBills(SupplierId, SupplierInvoiceNumber)
    WHERE SupplierInvoiceNumber IS NOT NULL;
CREATE INDEX IX_SupplierBills_SupplierDate
    ON SupplierBills(SupplierId, BillDate);

CREATE TABLE SupplierPayments (
    PaymentId TEXT NOT NULL PRIMARY KEY,
    PaymentNumber TEXT NOT NULL UNIQUE,
    SupplierId TEXT NOT NULL REFERENCES Suppliers(SupplierId),
    SupplierNameSnapshot TEXT NOT NULL,
    PaidUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    Method TEXT NOT NULL CHECK (Method IN ('cash', 'M-Pesa', 'bank transfer', 'other')),
    Reference TEXT,
    Notes TEXT,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE INDEX IX_SupplierPayments_SupplierDate
    ON SupplierPayments(SupplierId, BusinessDate);

CREATE TABLE SupplierAccountNotes (
    AccountNoteId TEXT NOT NULL PRIMARY KEY,
    NoteNumber TEXT NOT NULL UNIQUE,
    SupplierId TEXT NOT NULL REFERENCES Suppliers(SupplierId),
    SupplierNameSnapshot TEXT NOT NULL,
    NoteType TEXT NOT NULL CHECK (NoteType IN ('credit', 'debit')),
    SupplierReference TEXT,
    NoteDate TEXT NOT NULL,
    EnteredUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    Reason TEXT NOT NULL CHECK (length(trim(Reason)) > 0),
    RelatedBillId TEXT REFERENCES SupplierBills(BillId),
    SupplierReturnId TEXT REFERENCES SupplierReturns(SupplierReturnId),
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId),
    CHECK (RelatedBillId IS NULL OR SupplierReturnId IS NULL)
);

CREATE INDEX IX_SupplierAccountNotes_SupplierDate
    ON SupplierAccountNotes(SupplierId, NoteDate);
CREATE UNIQUE INDEX UX_SupplierAccountNotes_SupplierReference
    ON SupplierAccountNotes(SupplierId, SupplierReference)
    WHERE SupplierReference IS NOT NULL;

CREATE TABLE CashDrawerOutflows (
    OutflowId TEXT NOT NULL PRIMARY KEY,
    SupplierPaymentId TEXT NOT NULL UNIQUE REFERENCES SupplierPayments(PaymentId),
    OccurredUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    Reason TEXT NOT NULL,
    UserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE INDEX IX_CashDrawerOutflows_BusinessDate
    ON CashDrawerOutflows(BusinessDate);
