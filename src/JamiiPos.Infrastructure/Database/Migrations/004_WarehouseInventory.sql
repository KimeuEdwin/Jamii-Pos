CREATE TABLE WarehouseStock (
    ProductId TEXT NOT NULL PRIMARY KEY REFERENCES Products(ProductId),
    StockQuantity INTEGER NOT NULL DEFAULT 0 CHECK (StockQuantity >= 0)
);

INSERT INTO WarehouseStock (ProductId, StockQuantity)
SELECT ProductId, 0
FROM Products
WHERE TracksStock = 1;

CREATE TABLE WarehouseTransfers (
    TransferId TEXT NOT NULL PRIMARY KEY,
    OccurredUtc TEXT NOT NULL,
    UserId TEXT NOT NULL REFERENCES Users(UserId),
    Reference TEXT
);

CREATE TABLE WarehouseTransferLines (
    TransferLineId TEXT NOT NULL PRIMARY KEY,
    TransferId TEXT NOT NULL REFERENCES WarehouseTransfers(TransferId),
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    ProductNameSnapshot TEXT NOT NULL,
    Quantity INTEGER NOT NULL CHECK (Quantity > 0),
    WarehouseBeforeQuantity INTEGER NOT NULL CHECK (WarehouseBeforeQuantity >= 0),
    WarehouseAfterQuantity INTEGER NOT NULL CHECK (WarehouseAfterQuantity >= 0),
    MainStoreBeforeQuantity INTEGER NOT NULL CHECK (MainStoreBeforeQuantity >= 0),
    MainStoreAfterQuantity INTEGER NOT NULL CHECK (MainStoreAfterQuantity >= 0),
    UNIQUE (TransferId, ProductId)
);

CREATE TABLE WarehouseMovements (
    WarehouseMovementId TEXT NOT NULL PRIMARY KEY,
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    OccurredUtc TEXT NOT NULL,
    QuantityDelta INTEGER NOT NULL CHECK (QuantityDelta != 0),
    MovementType TEXT NOT NULL CHECK (MovementType IN ('supplier_receipt', 'transfer_to_store')),
    Reason TEXT,
    UserId TEXT NOT NULL REFERENCES Users(UserId),
    SupplierId TEXT REFERENCES Suppliers(SupplierId),
    SupplierReference TEXT,
    UnitCostKes INTEGER CHECK (UnitCostKes IS NULL OR UnitCostKes >= 0),
    TransferId TEXT REFERENCES WarehouseTransfers(TransferId),
    CHECK (
        (MovementType = 'supplier_receipt' AND QuantityDelta > 0
            AND SupplierId IS NOT NULL AND UnitCostKes IS NOT NULL AND TransferId IS NULL)
        OR
        (MovementType = 'transfer_to_store' AND QuantityDelta < 0
            AND TransferId IS NOT NULL AND SupplierId IS NULL AND UnitCostKes IS NULL)
    )
);

CREATE INDEX IX_WarehouseMovements_ProductDate
    ON WarehouseMovements(ProductId, OccurredUtc);
CREATE INDEX IX_WarehouseTransferLines_TransferId
    ON WarehouseTransferLines(TransferId);
