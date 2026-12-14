using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class SaleCorrectionTests
{
    [Fact]
    public void VoidCreatesReversalPaymentAndRestocksTrackedProduct()
    {
        using var fixture = new CorrectionFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var original = fixture.Pos.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 100));

        Assert.Equal(78, fixture.Catalog.FindProducts("JB-STAT-001").Single().StockQuantity);
        var correction = fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
            manager.UserId,
            original.ReceiptNumber,
            SaleCorrectionType.Void,
            "Wrong item entered"));

        Assert.Equal(SaleCorrectionType.Void, correction.Type);
        Assert.Equal(100, correction.RefundedCashKes);
        Assert.Equal(2, correction.RestockedItemCount);
        Assert.Equal(80, fixture.Catalog.FindProducts("JB-STAT-001").Single().StockQuantity);

        using var connection = fixture.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.DocumentType, s.OriginalSaleId, s.Reason,
                s.SubtotalKes, s.TotalKes,
                p.Direction, p.AmountKes,
                sm.QuantityDelta, sm.MovementType
            FROM Sales s
            JOIN Payments p ON p.SaleId = s.SaleId
            JOIN StockMovements sm ON sm.SaleId = s.SaleId
            WHERE s.DocumentType = 'void';
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("void", reader.GetString(0));
        Assert.Equal(original.SaleId.ToString("D"), reader.GetString(1));
        Assert.Equal("Wrong item entered", reader.GetString(2));
        Assert.Equal(-100, reader.GetInt64(3));
        Assert.Equal(-100, reader.GetInt64(4));
        Assert.Equal("out", reader.GetString(5));
        Assert.Equal(100, reader.GetInt64(6));
        Assert.Equal(2, reader.GetInt32(7));
        Assert.Equal("void", reader.GetString(8));
    }

    [Fact]
    public void ReturnRestocksAndCannotBeCorrectedTwice()
    {
        using var fixture = new CorrectionFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var original = fixture.Pos.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 1)],
            SaleDiscountKes: 0,
            CashTenderedKes: 50));

        var correction = fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
            manager.UserId,
            original.ReceiptNumber,
            SaleCorrectionType.Return,
            "Customer returned item"));

        Assert.Equal(SaleCorrectionType.Return, correction.Type);
        Assert.Equal(50, correction.RefundedCashKes);
        Assert.Equal(80, fixture.Catalog.FindProducts("JB-STAT-001").Single().StockQuantity);
        Assert.Throws<InvalidOperationException>(() =>
            fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
                manager.UserId,
                original.ReceiptNumber,
                SaleCorrectionType.Return,
                "Duplicate return")));
    }

    [Fact]
    public void CashierCannotVoidSale()
    {
        using var fixture = new CorrectionFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(
            manager.UserId,
            "Cashier",
            "4321",
            PosUserRole.Cashier);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var original = fixture.Pos.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 1)],
            SaleDiscountKes: 0,
            CashTenderedKes: 50));

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
                cashier.UserId,
                original.ReceiptNumber,
                SaleCorrectionType.Void,
                "Not permitted")));

        Assert.Equal(79, fixture.Catalog.FindProducts("JB-STAT-001").Single().StockQuantity);
    }

    [Fact]
    public void UnknownReceiptCannotBeCorrected()
    {
        using var fixture = new CorrectionFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");

        Assert.Throws<KeyNotFoundException>(() =>
            fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
                manager.UserId,
                "20261399-9999",
                SaleCorrectionType.Return,
                "Unknown receipt")));
    }

    private sealed class CorrectionFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosCorrectionTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public CorrectionFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "corrections.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Users = new PosStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Pos = Users;
            Corrections = new SaleCorrectionStore(_database);
        }

        public string DatabasePath { get; }
        public PosStore Users { get; }
        public ProductCatalogStore Catalog { get; }
        public PosStore Pos { get; }
        public SaleCorrectionStore Corrections { get; }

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

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
