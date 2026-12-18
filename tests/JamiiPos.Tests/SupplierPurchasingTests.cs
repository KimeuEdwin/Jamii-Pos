using System.Globalization;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class SupplierPurchasingTests
{
    [Fact]
    public void SupplierDirectorySavesContactDetailsAndRejectsDuplicateNames()
    {
        using var fixture = new SupplierFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.Suppliers.Save(new SaveSupplierRequest(
            manager.UserId,
            null,
            "Machakos Books",
            "Amina",
            "0712345678",
            "orders@example.test",
            "Machakos",
            "Call before delivery"));

        Assert.Equal("Machakos Books", Assert.Single(fixture.Suppliers.FindSuppliers("Amina")).Name);
        Assert.Equal("orders@example.test", supplier.Email);
        Assert.Throws<InvalidOperationException>(() =>
            fixture.Suppliers.Save(new SaveSupplierRequest(
                manager.UserId,
                null,
                "machakos books",
                null,
                null,
                null,
                null,
                null)));

        var updated = fixture.Suppliers.Save(new SaveSupplierRequest(
            manager.UserId,
            supplier.SupplierId,
            "Machakos Books",
            "Amina",
            "0700000000",
            supplier.Email,
            supplier.Address,
            supplier.Notes));
        Assert.Equal("0700000000", updated.Phone);
        Assert.Equal(supplier.SupplierId, updated.SupplierId);
    }

    [Fact]
    public void CashierCannotCreateSupplierOrdersOrReturnNotes()
    {
        using var fixture = new SupplierFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var supplier = fixture.CreateSupplier(manager.UserId);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Suppliers.Save(new SaveSupplierRequest(
                cashier.UserId,
                null,
                "Unapproved supplier",
                null,
                null,
                null,
                null,
                null)));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Purchasing.SaveDraft(new SavePurchaseOrderDraftRequest(
                cashier.UserId,
                null,
                supplier.SupplierId,
                null,
                null,
                [new PurchaseOrderLineRequest(product.ProductId, 2, 20)])));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Purchasing.CreateSupplierReturn(new CreateSupplierReturnRequest(
                cashier.UserId,
                supplier.SupplierId,
                "Damaged",
                null,
                null,
                [new SupplierReturnLineRequest(product.ProductId, 1)])));

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM PurchaseOrders;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM SupplierReturns;"));
    }

    [Fact]
    public void PurchaseOrderSupportsPartialReceiptsIntoWarehouseAndUpdatesPurchaseCost()
    {
        using var fixture = new SupplierFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.CreateSupplier(manager.UserId);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var order = fixture.Purchasing.SaveDraft(new SavePurchaseOrderDraftRequest(
            manager.UserId,
            null,
            supplier.SupplierId,
            DateOnly.FromDateTime(DateTime.Today.AddDays(7)),
            "Deliver next week",
            [new PurchaseOrderLineRequest(product.ProductId, 10, 42)]));

        Assert.StartsWith($"PO-{DateTime.Today:yyyyMMdd}-", order.OrderNumber);
        Assert.Equal("draft", order.Status);
        Assert.Equal(0, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        order = fixture.Purchasing.MarkPurchaseOrderOrdered(manager.UserId, order.PurchaseOrderId);

        var receipt = fixture.Purchasing.ReceivePurchaseOrder(new ReceivePurchaseOrderRequest(
            manager.UserId,
            order.PurchaseOrderId,
            "DN-100",
            [new ReceivePurchaseOrderLineRequest(order.Lines[0].PurchaseOrderLineId, 3)]));
        Assert.Equal("partially_received", receipt.Status);
        Assert.Equal(3, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        Assert.Equal(42, Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001")).PurchasePriceKes);

        var remainingOrder = fixture.Purchasing.GetPurchaseOrder(order.PurchaseOrderId)!;
        var finalReceipt = fixture.Purchasing.ReceivePurchaseOrder(new ReceivePurchaseOrderRequest(
            manager.UserId,
            order.PurchaseOrderId,
            "DN-101",
            [
                new ReceivePurchaseOrderLineRequest(
                    remainingOrder.Lines[0].PurchaseOrderLineId,
                    remainingOrder.Lines[0].OutstandingQuantity)
            ]));

        Assert.Equal("received", finalReceipt.Status);
        Assert.Equal(10, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        Assert.Equal(80, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).MainStoreQuantity);
        Assert.Equal(2, fixture.ReadInt32("SELECT COUNT(*) FROM PurchaseOrderReceipts;"));
        Assert.Equal(2, fixture.ReadInt32(
            "SELECT COUNT(*) FROM WarehouseMovements WHERE MovementType = 'supplier_receipt' AND PurchaseOrderReceiptId IS NOT NULL;"));
    }

    [Fact]
    public void PurchaseOrderCannotReceiveMoreThanOutstandingQuantity()
    {
        using var fixture = new SupplierFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.CreateSupplier(manager.UserId);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var order = fixture.Purchasing.SaveDraft(new SavePurchaseOrderDraftRequest(
            manager.UserId,
            null,
            supplier.SupplierId,
            null,
            null,
            [new PurchaseOrderLineRequest(product.ProductId, 2, 45)]));
        order = fixture.Purchasing.MarkPurchaseOrderOrdered(manager.UserId, order.PurchaseOrderId);

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Purchasing.ReceivePurchaseOrder(new ReceivePurchaseOrderRequest(
                manager.UserId,
                order.PurchaseOrderId,
                null,
                [new ReceivePurchaseOrderLineRequest(order.Lines[0].PurchaseOrderLineId, 3)])));

        Assert.Equal(0, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        Assert.Equal("ordered", fixture.Purchasing.GetPurchaseOrder(order.PurchaseOrderId)!.Status);
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM PurchaseOrderReceipts;"));
    }

    [Fact]
    public void PostingSupplierReturnReducesWarehouseOnceAndKeepsTheReturnAudit()
    {
        using var fixture = new SupplierFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.CreateSupplier(manager.UserId);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        fixture.Warehouse.Receive(new ReceiveWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            10,
            supplier.Name,
            "INV-25",
            42));

        var note = fixture.Purchasing.CreateSupplierReturn(new CreateSupplierReturnRequest(
            manager.UserId,
            supplier.SupplierId,
            "Damaged on delivery",
            "RETURN-18",
            "Supplier to advise credit",
            [new SupplierReturnLineRequest(product.ProductId, 4)]));
        Assert.StartsWith($"SRN-{DateTime.Today:yyyyMMdd}-", note.ReturnNumber);
        Assert.Equal(168, note.TotalKes);
        Assert.Equal("draft", note.Status);
        Assert.Equal(10, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);

        var posted = fixture.Purchasing.PostSupplierReturn(manager.UserId, note.SupplierReturnId);
        Assert.Equal("posted", posted.Status);
        Assert.Equal(6, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        Assert.Equal("Manager", posted.PostedByName);
        var movement = fixture.Warehouse.GetRecentMovements()[0];
        Assert.Equal(-4, movement.QuantityDelta);
        Assert.Equal("supplier_return", movement.MovementType);
        Assert.Equal(supplier.Name, movement.SupplierName);
        Assert.Equal("RETURN-18", movement.Reference);

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Purchasing.PostSupplierReturn(manager.UserId, note.SupplierReturnId));
        Assert.Equal(6, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        Assert.Equal(1, fixture.ReadInt32(
            "SELECT COUNT(*) FROM WarehouseMovements WHERE MovementType = 'supplier_return';"));
    }

    [Fact]
    public void SupplierReturnCannotBePostedWhenWarehouseDoesNotHaveEnoughStock()
    {
        using var fixture = new SupplierFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.CreateSupplier(manager.UserId);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        fixture.Warehouse.Receive(new ReceiveWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            2,
            supplier.Name,
            null,
            42));
        var note = fixture.Purchasing.CreateSupplierReturn(new CreateSupplierReturnRequest(
            manager.UserId,
            supplier.SupplierId,
            "Return excess",
            null,
            null,
            [new SupplierReturnLineRequest(product.ProductId, 3)]));

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Purchasing.PostSupplierReturn(manager.UserId, note.SupplierReturnId));

        Assert.Equal("draft", fixture.Purchasing.GetSupplierReturn(note.SupplierReturnId)!.Status);
        Assert.Equal(2, Assert.Single(fixture.Warehouse.FindProducts("JB-STAT-001")).WarehouseQuantity);
        Assert.Equal(0, fixture.ReadInt32(
            "SELECT COUNT(*) FROM WarehouseMovements WHERE MovementType = 'supplier_return';"));
    }

    private sealed class SupplierFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosSupplierPurchasingTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public SupplierFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "supplier-purchasing.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Suppliers = new SupplierStore(_database);
            Purchasing = new SupplierPurchasingStore(_database);
            Warehouse = new WarehouseInventoryStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Users = new PosStore(_database);
        }

        public string DatabasePath { get; }
        public SupplierStore Suppliers { get; }
        public SupplierPurchasingStore Purchasing { get; }
        public WarehouseInventoryStore Warehouse { get; }
        public ProductCatalogStore Catalog { get; }
        public PosStore Users { get; }

        public SupplierRecord CreateSupplier(Guid managerUserId) =>
            Suppliers.Save(new SaveSupplierRequest(
                managerUserId,
                null,
                "Local Paper Supplier",
                null,
                null,
                null,
                null,
                null));

        public int ReadInt32(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
