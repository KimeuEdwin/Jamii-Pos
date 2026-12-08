CREATE TABLE Suppliers (
    SupplierId TEXT NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL UNIQUE,
    Phone TEXT,
    Email TEXT,
    Notes TEXT
);

CREATE TABLE Products (
    ProductId TEXT NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL,
    Category TEXT NOT NULL CHECK (Category IN ('books', 'stationery', 'paper', 'services')),
    Barcode TEXT UNIQUE,
    PurchasePriceKes INTEGER NOT NULL CHECK (PurchasePriceKes >= 0),
    SellingPriceKes INTEGER NOT NULL CHECK (SellingPriceKes >= 0),
    StockQuantity INTEGER NOT NULL DEFAULT 0 CHECK (StockQuantity >= 0),
    ReorderLevel INTEGER NOT NULL DEFAULT 0 CHECK (ReorderLevel >= 0),
    TracksStock INTEGER NOT NULL CHECK (TracksStock IN (0, 1)),
    SupplierId TEXT REFERENCES Suppliers(SupplierId),
    IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0, 1)),
    CHECK (TracksStock = 1 OR StockQuantity = 0)
);

CREATE INDEX IX_Products_Name ON Products(Name COLLATE NOCASE);
CREATE INDEX IX_Products_Category ON Products(Category);
CREATE INDEX IX_Products_LowStock ON Products(StockQuantity, ReorderLevel)
    WHERE TracksStock = 1 AND IsActive = 1;

CREATE TABLE Users (
    UserId TEXT NOT NULL PRIMARY KEY,
    DisplayName TEXT NOT NULL,
    Role TEXT NOT NULL CHECK (Role IN ('cashier', 'manager')),
    PinSalt BLOB NOT NULL,
    PinHash BLOB NOT NULL,
    IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0, 1))
);

CREATE TABLE Sales (
    SaleId TEXT NOT NULL PRIMARY KEY,
    ReceiptNumber TEXT NOT NULL UNIQUE,
    OccurredUtc TEXT NOT NULL,
    BusinessDate TEXT NOT NULL,
    UserId TEXT NOT NULL REFERENCES Users(UserId),
    DocumentType TEXT NOT NULL CHECK (DocumentType IN ('sale', 'void', 'return')),
    OriginalSaleId TEXT REFERENCES Sales(SaleId),
    Reason TEXT,
    SubtotalKes INTEGER NOT NULL,
    LineDiscountKes INTEGER NOT NULL CHECK (LineDiscountKes >= 0),
    SaleDiscountKes INTEGER NOT NULL CHECK (SaleDiscountKes >= 0),
    TotalKes INTEGER NOT NULL,
    CHECK (
        (DocumentType = 'sale' AND OriginalSaleId IS NULL AND Reason IS NULL
            AND SubtotalKes >= 0 AND TotalKes >= 0)
        OR
        (DocumentType IN ('void', 'return') AND OriginalSaleId IS NOT NULL
            AND Reason IS NOT NULL AND length(trim(Reason)) > 0
            AND SubtotalKes <= 0 AND TotalKes <= 0)
    )
);

CREATE INDEX IX_Sales_BusinessDate ON Sales(BusinessDate);
CREATE INDEX IX_Sales_UserId ON Sales(UserId);

CREATE TABLE SaleLines (
    SaleLineId TEXT NOT NULL PRIMARY KEY,
    SaleId TEXT NOT NULL REFERENCES Sales(SaleId),
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    ProductNameSnapshot TEXT NOT NULL,
    Quantity INTEGER NOT NULL CHECK (Quantity != 0),
    UnitPriceKes INTEGER NOT NULL CHECK (UnitPriceKes >= 0),
    DiscountKes INTEGER NOT NULL CHECK (DiscountKes >= 0),
    LineTotalKes INTEGER NOT NULL,
    CHECK (
        (Quantity > 0 AND LineTotalKes >= 0)
        OR (Quantity < 0 AND LineTotalKes <= 0)
    )
);

CREATE INDEX IX_SaleLines_SaleId ON SaleLines(SaleId);
CREATE INDEX IX_SaleLines_ProductId ON SaleLines(ProductId);

CREATE TABLE Payments (
    PaymentId TEXT NOT NULL PRIMARY KEY,
    SaleId TEXT NOT NULL REFERENCES Sales(SaleId),
    Method TEXT NOT NULL CHECK (Method IN ('cash', 'M-Pesa', 'other')),
    Direction TEXT NOT NULL CHECK (Direction IN ('in', 'out')),
    AmountKes INTEGER NOT NULL CHECK (AmountKes > 0),
    ChangeKes INTEGER NOT NULL DEFAULT 0 CHECK (ChangeKes >= 0),
    CHECK (
        (Method = 'cash' AND
            ((Direction = 'in' AND ChangeKes <= AmountKes) OR
             (Direction = 'out' AND ChangeKes = 0)))
        OR
        (Method != 'cash' AND ChangeKes = 0)
    )
);

CREATE INDEX IX_Payments_SaleId ON Payments(SaleId);

CREATE TABLE StockMovements (
    StockMovementId TEXT NOT NULL PRIMARY KEY,
    ProductId TEXT NOT NULL REFERENCES Products(ProductId),
    OccurredUtc TEXT NOT NULL,
    QuantityDelta INTEGER NOT NULL CHECK (QuantityDelta != 0),
    MovementType TEXT NOT NULL CHECK (
        MovementType IN ('opening_balance', 'sale', 'return', 'supplier_receipt', 'adjustment', 'void')
    ),
    Reason TEXT,
    UserId TEXT REFERENCES Users(UserId),
    SaleId TEXT REFERENCES Sales(SaleId)
);

CREATE INDEX IX_StockMovements_ProductDate ON StockMovements(ProductId, OccurredUtc);
CREATE INDEX IX_StockMovements_SaleId ON StockMovements(SaleId);

CREATE TABLE CashClosings (
    CashClosingId TEXT NOT NULL PRIMARY KEY,
    BusinessDate TEXT NOT NULL UNIQUE,
    OpeningFloatKes INTEGER NOT NULL CHECK (OpeningFloatKes >= 0),
    ExpectedCashKes INTEGER NOT NULL CHECK (ExpectedCashKes >= 0),
    CountedCashKes INTEGER NOT NULL CHECK (CountedCashKes >= 0),
    DifferenceKes INTEGER NOT NULL,
    ClosedUtc TEXT NOT NULL,
    ClosedByUserId TEXT NOT NULL REFERENCES Users(UserId)
);

CREATE TABLE AppSettings (
    Key TEXT NOT NULL PRIMARY KEY,
    Value TEXT NOT NULL
);

INSERT INTO AppSettings (Key, Value) VALUES
    ('shop_name', 'Jamii Booksellers Limited'),
    ('shop_address', ''),
    ('shop_phone', ''),
    ('discount_manager_threshold_kes', '500');
