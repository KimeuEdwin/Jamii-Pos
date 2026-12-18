ALTER TABLE Suppliers ADD COLUMN ContactName TEXT;
ALTER TABLE Suppliers ADD COLUMN Address TEXT;

CREATE TABLE SupplierDocumentSequences (
    SequenceDate TEXT NOT NULL,
    DocumentType TEXT NOT NULL CHECK (
        DocumentType IN ('purchase_order', 'purchase_order_receipt', 'supplier_return')
    ),
    LastNumber INTEGER NOT NULL CHECK (LastNumber > 0),
    PRIMARY KEY (SequenceDate, DocumentType)
);

CREATE TABLE PurchaseOrders (
    PurchaseOrderId TEXT NOT NULL PRIMARY KEY,
    OrderNumber TEXT NOT NULL UNIQUE,
    SupplierId TEXT NOT NULL REFERENCES Suppliers(SupplierId),
    SupplierNameSnapshot TEXT NOT NULL,
    SupplierContactSnapshot TEXT,
    SupplierPhoneSnapshot TEXT,
    SupplierEmailSnapshot TEXT,
    SupplierAddressSnapshot TEXT,
    CreatedUtc TEXT NOT NULL,
    ExpectedDeliveryDate TEXT,
    Status TEXT NOT NULL CHECK (Status IN (
        'draft', 'ordered', 'partially_received', 'received', 'cancelled'
    )),
    Notes TEXT,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId),
    OrderedUtc TEXT,
    CancelledUtc TEXT
);

CREATE INDEX IX_PurchaseOrders_SupplierDate
    ON PurchaseOrders(SupplierId, CreatedUtc);
CREATE INDEX IX_PurchaseOrders_StatusDate
    ON PurchaseOrders(Status, CreatedUtc);

CREATE TABLE PurchaseOrderLines (
    PurchaseOrderLineId TEXT NOT NULL PRIMARY KEY,
    PurchaseOrderId TEXT NOT NULL REFERENCES PurchaseOrders(PurchaseOrderId),
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    ProductNameSnapshot TEXT NOT NULL,
    OrderedQuantity INTEGER NOT NULL CHECK (OrderedQuantity > 0),
    ReceivedQuantity INTEGER NOT NULL DEFAULT 0
        CHECK (ReceivedQuantity >= 0 AND ReceivedQuantity <= OrderedQuantity),
    UnitCostKes INTEGER NOT NULL CHECK (UnitCostKes >= 0),
    UNIQUE (PurchaseOrderId, ProductId)
);

CREATE INDEX IX_PurchaseOrderLines_OrderId
    ON PurchaseOrderLines(PurchaseOrderId);

CREATE TABLE PurchaseOrderReceipts (
    PurchaseOrderReceiptId TEXT NOT NULL PRIMARY KEY,
    ReceiptNumber TEXT NOT NULL UNIQUE,
    PurchaseOrderId TEXT NOT NULL REFERENCES PurchaseOrders(PurchaseOrderId),
    SupplierReference TEXT,
    ReceivedUtc TEXT NOT NULL,
    ReceivedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE INDEX IX_PurchaseOrderReceipts_OrderDate
    ON PurchaseOrderReceipts(PurchaseOrderId, ReceivedUtc);

CREATE TABLE SupplierReturns (
    SupplierReturnId TEXT NOT NULL PRIMARY KEY,
    ReturnNumber TEXT NOT NULL UNIQUE,
    SupplierId TEXT NOT NULL REFERENCES Suppliers(SupplierId),
    SupplierNameSnapshot TEXT NOT NULL,
    SupplierPhoneSnapshot TEXT,
    SupplierAddressSnapshot TEXT,
    CreatedUtc TEXT NOT NULL,
    Status TEXT NOT NULL CHECK (Status IN ('draft', 'posted', 'cancelled')),
    Reason TEXT NOT NULL,
    SupplierReference TEXT,
    Notes TEXT,
    CreatedByUserId TEXT NOT NULL REFERENCES Users(UserId),
    PostedUtc TEXT,
    PostedByUserId TEXT REFERENCES Users(UserId),
    CancelledUtc TEXT,
    CHECK (
        (Status = 'posted' AND PostedUtc IS NOT NULL AND PostedByUserId IS NOT NULL)
        OR
        (Status IN ('draft', 'cancelled') AND PostedUtc IS NULL AND PostedByUserId IS NULL)
    )
);

CREATE INDEX IX_SupplierReturns_SupplierDate
    ON SupplierReturns(SupplierId, CreatedUtc);
CREATE INDEX IX_SupplierReturns_StatusDate
    ON SupplierReturns(Status, CreatedUtc);

CREATE TABLE SupplierReturnLines (
    SupplierReturnLineId TEXT NOT NULL PRIMARY KEY,
    SupplierReturnId TEXT NOT NULL REFERENCES SupplierReturns(SupplierReturnId),
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    ProductNameSnapshot TEXT NOT NULL,
    Quantity INTEGER NOT NULL CHECK (Quantity > 0),
    UnitCostKes INTEGER NOT NULL CHECK (UnitCostKes >= 0),
    UNIQUE (SupplierReturnId, ProductId)
);

CREATE INDEX IX_SupplierReturnLines_ReturnId
    ON SupplierReturnLines(SupplierReturnId);

CREATE TABLE WarehouseMovements_006 (
    WarehouseMovementId TEXT NOT NULL PRIMARY KEY,
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    OccurredUtc TEXT NOT NULL,
    QuantityDelta INTEGER NOT NULL CHECK (QuantityDelta != 0),
    MovementType TEXT NOT NULL CHECK (
        MovementType IN ('supplier_receipt', 'transfer_to_store', 'supplier_return')
    ),
    Reason TEXT,
    UserId TEXT NOT NULL REFERENCES Users(UserId),
    SupplierId TEXT REFERENCES Suppliers(SupplierId),
    SupplierReference TEXT,
    UnitCostKes INTEGER CHECK (UnitCostKes IS NULL OR UnitCostKes >= 0),
    TransferId TEXT REFERENCES WarehouseTransfers(TransferId),
    PurchaseOrderReceiptId TEXT REFERENCES PurchaseOrderReceipts(PurchaseOrderReceiptId),
    SupplierReturnId TEXT REFERENCES SupplierReturns(SupplierReturnId),
    CHECK (
        (MovementType = 'supplier_receipt' AND QuantityDelta > 0
            AND SupplierId IS NOT NULL AND UnitCostKes IS NOT NULL
            AND TransferId IS NULL AND SupplierReturnId IS NULL)
        OR
        (MovementType = 'transfer_to_store' AND QuantityDelta < 0
            AND TransferId IS NOT NULL AND SupplierId IS NULL AND UnitCostKes IS NULL
            AND PurchaseOrderReceiptId IS NULL AND SupplierReturnId IS NULL)
        OR
        (MovementType = 'supplier_return' AND QuantityDelta < 0
            AND SupplierId IS NOT NULL AND UnitCostKes IS NOT NULL AND TransferId IS NULL
            AND PurchaseOrderReceiptId IS NULL AND SupplierReturnId IS NOT NULL)
    )
);

INSERT INTO WarehouseMovements_006 (
    WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
    MovementType, Reason, UserId, SupplierId, SupplierReference,
    UnitCostKes, TransferId
)
SELECT WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
    MovementType, Reason, UserId, SupplierId, SupplierReference,
    UnitCostKes, TransferId
FROM WarehouseMovements;

DROP INDEX IX_WarehouseMovements_ProductDate;
DROP TABLE WarehouseMovements;
ALTER TABLE WarehouseMovements_006 RENAME TO WarehouseMovements;

CREATE INDEX IX_WarehouseMovements_ProductDate
    ON WarehouseMovements(ProductId, OccurredUtc);
CREATE INDEX IX_WarehouseMovements_SupplierDate
    ON WarehouseMovements(SupplierId, OccurredUtc);
