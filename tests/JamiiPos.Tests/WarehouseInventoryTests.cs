using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class WarehouseInventoryTests
{
    [Fact]
    public void MigrationStartsWarehouseAtZeroWithoutChangingMainStoreStock()
    {
        using var fixture = new WarehouseFixture();
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        var warehouseProduct = Assert.Single(fixture.Store.FindProducts("JB-STAT-001"));

        Assert.Equal(80, product.StockQuantity);
        Assert.Equal(80, warehouseProduct.MainStoreQuantity);
        Assert.Equal(0, warehouseProduct.WarehouseQuantity);
    }

    [Fact]
    public void SupplierReceiptAddsWarehouseStockWithoutChangingMainStoreStock()
    {
        using var fixture = new WarehouseFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        var receipt = fixture.Store.Receive(new ReceiveWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            Quantity: 10,
            SupplierName: "Local Paper Supplier",
            SupplierReference: "INV-W-104",
            UnitCostKes: 42));

        var warehouseProduct = Assert.Single(fixture.Store.FindProducts("JB-STAT-001"));
        Assert.Equal(0, receipt.PreviousWarehouseQuantity);
        Assert.Equal(10, receipt.NewWarehouseQuantity);
        Assert.Equal(80, warehouseProduct.MainStoreQuantity);
        Assert.Equal(10, warehouseProduct.WarehouseQuantity);
        Assert.Equal(42, warehouseProduct.PurchasePriceKes);

        var movement = Assert.Single(fixture.Store.GetRecentMovements());
        Assert.Equal(10, movement.QuantityDelta);
        Assert.Equal("supplier_receipt", movement.MovementType);
        Assert.Equal("Local Paper Supplier", movement.SupplierName);
        Assert.Equal("INV-W-104", movement.Reference);
        Assert.Equal("Manager", movement.UserName);
    }

    [Fact]
    public void TransferUpdatesBothBalancesAndRecordsTheManagerAndReference()
    {
        using var fixture = new WarehouseFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        fixture.Store.Receive(new ReceiveWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            12,
            "Local Paper Supplier",
            null,
            42));

        var transfer = fixture.Store.TransferToMainStore(new TransferWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            Quantity: 5,
            Reference: "TR-104"));

        var warehouseProduct = Assert.Single(fixture.Store.FindProducts("JB-STAT-001"));
        Assert.Equal(12, transfer.PreviousWarehouseQuantity);
        Assert.Equal(7, transfer.NewWarehouseQuantity);
        Assert.Equal(80, transfer.PreviousMainStoreQuantity);
        Assert.Equal(85, transfer.NewMainStoreQuantity);
        Assert.Equal(7, warehouseProduct.WarehouseQuantity);
        Assert.Equal(85, warehouseProduct.MainStoreQuantity);

        using var connection = fixture.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.Quantity, l.WarehouseBeforeQuantity, l.WarehouseAfterQuantity,
                l.MainStoreBeforeQuantity, l.MainStoreAfterQuantity, t.Reference, u.DisplayName
            FROM WarehouseTransferLines l
            JOIN WarehouseTransfers t ON t.TransferId = l.TransferId
            JOIN Users u ON u.UserId = t.UserId
            WHERE l.TransferId = $transferId;
            """;
        command.Parameters.AddWithValue("$transferId", transfer.TransferId.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(5, reader.GetInt32(0));
        Assert.Equal(12, reader.GetInt32(1));
        Assert.Equal(7, reader.GetInt32(2));
        Assert.Equal(80, reader.GetInt32(3));
        Assert.Equal(85, reader.GetInt32(4));
        Assert.Equal("TR-104", reader.GetString(5));
        Assert.Equal("Manager", reader.GetString(6));

        var movement = Assert.Single(fixture.Store.GetRecentMovements());
        Assert.Equal(-5, movement.QuantityDelta);
        Assert.Equal("transfer_to_store", movement.MovementType);
        Assert.Contains("TR-104", movement.Reference);
    }

    [Fact]
    public void TransferCannotExceedWarehouseBalanceAndDoesNotChangeEitherLocation()
    {
        using var fixture = new WarehouseFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        fixture.Store.Receive(new ReceiveWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            3,
            "Local Paper Supplier",
            null,
            42));

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Store.TransferToMainStore(new TransferWarehouseStockRequest(
                manager.UserId,
                product.ProductId,
                4,
                null)));

        var warehouseProduct = Assert.Single(fixture.Store.FindProducts("JB-STAT-001"));
        Assert.Equal(3, warehouseProduct.WarehouseQuantity);
        Assert.Equal(80, warehouseProduct.MainStoreQuantity);
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM WarehouseTransfers;"));
    }

    [Fact]
    public void CashierCannotReceiveOrTransferWarehouseStock()
    {
        using var fixture = new WarehouseFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Store.Receive(new ReceiveWarehouseStockRequest(
                cashier.UserId, product.ProductId, 5, "Supplier", null, 20)));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Store.TransferToMainStore(new TransferWarehouseStockRequest(
                cashier.UserId, product.ProductId, 1, null)));

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM WarehouseMovements;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Suppliers WHERE Name = 'Supplier';"));
    }

    private sealed class WarehouseFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosWarehouseTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public WarehouseFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "warehouse.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Store = new WarehouseInventoryStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Users = new PosStore(_database);
        }

        public string DatabasePath { get; }
        public WarehouseInventoryStore Store { get; }
        public ProductCatalogStore Catalog { get; }
        public PosStore Users { get; }

        public SqliteConnection OpenConnection()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true
            }.ToString());
            connection.Open();
            return connection;
        }

        public int ReadInt32(string sql)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
