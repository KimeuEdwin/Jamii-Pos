ALTER TABLE StockMovements
    ADD COLUMN SupplierId TEXT REFERENCES Suppliers(SupplierId);

ALTER TABLE StockMovements
    ADD COLUMN SupplierReference TEXT;

ALTER TABLE StockMovements
    ADD COLUMN UnitCostKes INTEGER CHECK (UnitCostKes IS NULL OR UnitCostKes >= 0);

CREATE INDEX IX_StockMovements_SupplierDate
    ON StockMovements(SupplierId, OccurredUtc);

CREATE TRIGGER TR_StockMovements_RequireSupplierReceiptDetails
BEFORE INSERT ON StockMovements
WHEN NEW.MovementType = 'supplier_receipt'
    AND (NEW.SupplierId IS NULL OR NEW.UnitCostKes IS NULL)
BEGIN
    SELECT RAISE(ABORT, 'Supplier receipts require a supplier and unit cost.');
END;
