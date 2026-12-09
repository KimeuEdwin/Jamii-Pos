using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class StockReceivingTests
{
    [Fact]
    public void SupplierReceiptUpdatesStockAndPurchasePriceAtomically()
    {
        using var fixture = new ReceivingFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        var receipt = fixture.Store.Receive(new ReceiveStockRequest(
            manager.UserId,
            product.ProductId,
            Quantity: 10,
            SupplierName: "Local Paper Supplier",
            SupplierReference: "INV-104",
            UnitCostKes: 42));

        Assert.Equal(80, receipt.PreviousStock);
        Assert.Equal(90, receipt.NewStock);
        Assert.Equal("Local Paper Supplier", receipt.SupplierName);
        Assert.Equal(42, Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001")).PurchasePriceKes);

        using var connection = fixture.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.QuantityDelta, m.MovementType, m.SupplierReference, m.UnitCostKes,
                u.DisplayName, s.Name
            FROM StockMovements m
            JOIN Users u ON u.UserId = m.UserId
            JOIN Suppliers s ON s.SupplierId = m.SupplierId
            WHERE m.ProductId = $productId AND m.MovementType = 'supplier_receipt';
            """;
        command.Parameters.AddWithValue("$productId", product.ProductId.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(10, reader.GetInt32(0));
        Assert.Equal("supplier_receipt", reader.GetString(1));
        Assert.Equal("INV-104", reader.GetString(2));
        Assert.Equal(42, reader.GetInt64(3));
        Assert.Equal("Manager", reader.GetString(4));
        Assert.Equal("Local Paper Supplier", reader.GetString(5));
    }

    [Fact]
    public void CashierCannotReceiveStock()
    {
        using var fixture = new ReceivingFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            fixture.Store.Receive(new ReceiveStockRequest(
                cashier.UserId,
                product.ProductId,
                5,
                "Unapproved supplier",
                null,
                20));
        });

        Assert.Equal(80, Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001")).StockQuantity);
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Suppliers WHERE Name = 'Unapproved supplier';"));
        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'supplier_receipt';"));
    }

    [Fact]
    public void ServiceCannotReceiveStock()
    {
        using var fixture = new ReceivingFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var service = Assert.Single(fixture.Catalog.FindProducts("JB-SERVICE-001"));

        Assert.Throws<InvalidOperationException>(() =>
        {
            fixture.Store.Receive(new ReceiveStockRequest(
                manager.UserId,
                service.ProductId,
                1,
                "Service supplier",
                null,
                0));
        });

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Suppliers WHERE Name = 'Service supplier';"));
        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'supplier_receipt';"));
    }

    [Fact]
    public void StockOverflowRollsBackReceiptAndSupplierCreation()
    {
        using var fixture = new ReceivingFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        fixture.Execute(
            "UPDATE Products SET StockQuantity = 2147483647 WHERE ProductId = $productId;",
            product.ProductId);

        Assert.Throws<OverflowException>(() =>
        {
            fixture.Store.Receive(new ReceiveStockRequest(
                manager.UserId,
                product.ProductId,
                1,
                "Supplier should roll back",
                "INV-OVERFLOW",
                99));
        });

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Suppliers WHERE Name = 'Supplier should roll back';"));
        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'supplier_receipt';"));
    }

    private sealed class ReceivingFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosStockReceivingTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public ReceivingFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "receiving.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Store = new StockReceivingStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Users = new PosStore(_database);
        }

        public string DatabasePath { get; }
        public StockReceivingStore Store { get; }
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

        public void Execute(string sql, Guid productId)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$productId", productId.ToString("D"));
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
