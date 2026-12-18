using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class CheckoutTests
{
    [Fact]
    public void CashSaleStoresPaymentAndReducesTrackedStock()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Store.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Store.SearchProducts("JB-STAT-001"));

        var sale = fixture.Store.CompleteCashSale(new CashSaleRequest(
            cashier.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 200));

        Assert.Equal(100, sale.TotalKes);
        Assert.Equal(100, sale.ChangeKes);
        Assert.Equal(78, fixture.Store.GetStockQuantity(product.ProductId));
        Assert.Equal($"{DateTime.Now:yyyyMMdd}-0001", sale.ReceiptNumber);

        using var connection = new SqliteConnection(fixture.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.TotalKes, p.Method, p.AmountKes, p.ChangeKes, sl.Quantity, sm.QuantityDelta
            FROM Sales s
            JOIN Payments p ON p.SaleId = s.SaleId
            JOIN SaleLines sl ON sl.SaleId = s.SaleId
            JOIN StockMovements sm ON sm.SaleId = s.SaleId
            WHERE s.SaleId = $saleId;
            """;
        command.Parameters.AddWithValue("$saleId", sale.SaleId.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(100, reader.GetInt64(0));
        Assert.Equal("cash", reader.GetString(1));
        Assert.Equal(200, reader.GetInt64(2));
        Assert.Equal(100, reader.GetInt64(3));
        Assert.Equal(2, reader.GetInt32(4));
        Assert.Equal(-2, reader.GetInt32(5));
    }

    [Fact]
    public void RepeatingTheSameSaleRequestReturnsOriginalSaleWithoutReducingStockAgain()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Store.SearchProducts("JB-STAT-001"));
        var request = new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 100,
            RequestId: Guid.NewGuid());

        var firstResult = fixture.Store.CompleteCashSale(request);
        var retryResult = fixture.Store.CompleteCashSale(request);

        Assert.Equal(firstResult, retryResult);
        Assert.Equal(78, fixture.Store.GetStockQuantity(product.ProductId));
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM Sales WHERE ClientRequestId IS NOT NULL;"));
    }

    [Fact]
    public void ReusingASaleRequestIdForDifferentSaleIsRejected()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Store.SearchProducts("JB-STAT-001"));
        var requestId = Guid.NewGuid();
        var request = new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 100,
            RequestId: requestId);
        fixture.Store.CompleteCashSale(request);

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Store.CompleteCashSale(request with
            {
                Lines = [new CheckoutLineRequest(product.ProductId, 1)],
                CashTenderedKes = 50
            }));

        Assert.Equal(78, fixture.Store.GetStockQuantity(product.ProductId));
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM Sales;"));
    }

    [Fact]
    public void SaleWithInsufficientCashDoesNotChangeStockOrRecordSale()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Store.SearchProducts("JB-STAT-001"));

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Store.CompleteCashSale(new CashSaleRequest(
                manager.UserId,
                [new CheckoutLineRequest(product.ProductId, 2)],
                SaleDiscountKes: 0,
                CashTenderedKes: 99)));

        Assert.Equal(80, fixture.Store.GetStockQuantity(product.ProductId));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Payments;"));
    }

    [Fact]
    public void DiscountAboveThresholdRequiresManagerApproval()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Store.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Store.SearchProducts("JB-STAT-001"));

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Store.CompleteCashSale(new CashSaleRequest(
                cashier.UserId,
                [new CheckoutLineRequest(product.ProductId, 12, 501)],
                SaleDiscountKes: 0,
                CashTenderedKes: 100)));

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Store.CompleteCashSale(new CashSaleRequest(
                cashier.UserId,
                [new CheckoutLineRequest(product.ProductId, 12, 501)],
                SaleDiscountKes: 0,
                CashTenderedKes: 100,
                ManagerApproverUserId: manager.UserId,
                ManagerApproverPin: "9999")));

        var sale = fixture.Store.CompleteCashSale(new CashSaleRequest(
            cashier.UserId,
            [new CheckoutLineRequest(product.ProductId, 12, 501)],
            SaleDiscountKes: 0,
            CashTenderedKes: 100,
            ManagerApproverUserId: manager.UserId,
            ManagerApproverPin: "1234"));

        Assert.Equal(99, sale.TotalKes);
        Assert.Equal(1, sale.ChangeKes);
    }

    [Fact]
    public void PinAuthenticationUsesStoredUserAndRejectsWrongPin()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");

        Assert.Equal(manager, fixture.Store.Authenticate("manager", "1234"));
        Assert.Null(fixture.Store.Authenticate("Manager", "9999"));
    }

    [Fact]
    public void ServiceSaleDoesNotCreateStockMovement()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var service = Assert.Single(fixture.Store.SearchProducts("JB-SERVICE-001"));

        var sale = fixture.Store.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(service.ProductId, 3)],
            SaleDiscountKes: 0,
            CashTenderedKes: 20));

        Assert.Equal(15, sale.TotalKes);
        Assert.Equal(0, fixture.Store.GetStockQuantity(service.ProductId));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE SaleId IS NOT NULL;"));
    }

    [Fact]
    public void SavedReceiptCanBeRetrievedWithOriginalLineAndPaymentDetails()
    {
        using var fixture = new StoreFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Store.SearchProducts("JB-STAT-001"));
        var sale = fixture.Store.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 150));

        var receipt = fixture.Store.FindReceipt(sale.ReceiptNumber)
            ?? throw new InvalidOperationException("The saved receipt was not found.");

        Assert.Equal(sale.ReceiptNumber, receipt.ReceiptNumber);
        Assert.Equal("Manager", receipt.CashierName);
        Assert.Equal("Jamii Booksellers Limited", receipt.ShopName);
        Assert.Equal("cash", receipt.PaymentMethod);
        Assert.Equal(150, receipt.CashReceivedKes);
        Assert.Equal(50, receipt.ChangeKes);
        var line = Assert.Single(receipt.Lines);
        Assert.Equal(product.Name, line.ProductName);
        Assert.Equal(2, line.Quantity);
        Assert.Equal(100, line.LineTotalKes);
        Assert.Null(fixture.Store.FindReceipt("not-a-receipt"));
    }

    private sealed class StoreFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public StoreFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "test.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Store = new PosStore(_database);
        }

        public string DatabasePath { get; }
        public string ConnectionString => new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            ForeignKeys = true
        }.ToString();
        public PosStore Store { get; }

        public int ReadInt32(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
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
