using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class DailyReportTests
{
    [Fact]
    public void ReportTotalsCashExpectedAndCategoryTopItemMatchCashSale()
    {
        using var fixture = new ReportFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        fixture.Pos.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 150));

        var report = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 100);

        Assert.Equal(100, report.GrossSalesKes);
        Assert.Equal(100, report.NetSalesKes);
        Assert.Equal(1, report.SaleCount);
        Assert.Equal(200, report.CashExpectedKes);
        Assert.Equal("stationery", Assert.Single(report.SalesByCategory).Category);
        Assert.Equal(100, Assert.Single(report.SalesByCategory).SalesKes);
        var top = Assert.Single(report.TopSellingItems);
        Assert.Equal(product.ProductId, top.ProductId);
        Assert.Equal(2, top.Quantity);
        Assert.Equal(100, top.SalesKes);
    }

    [Fact]
    public void CashCloseRecordsCountedAmountAndDifference()
    {
        using var fixture = new ReportFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        fixture.Pos.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2)],
            SaleDiscountKes: 0,
            CashTenderedKes: 150));

        var closing = fixture.Reports.CloseDay(manager.UserId, DateTime.Today, 100, 190);

        Assert.Equal(200, closing.ExpectedCashKes);
        Assert.Equal(190, closing.CountedCashKes);
        Assert.Equal(-10, closing.DifferenceKes);
        Assert.Equal("Manager", closing.ClosedByName);

        var report = fixture.Reports.GetReport(DateTime.Today);
        Assert.NotNull(report.Closing);
        Assert.Equal(closing.DifferenceKes, report.Closing.DifferenceKes);
        Assert.Throws<InvalidOperationException>(() =>
            fixture.Reports.CloseDay(manager.UserId, DateTime.Today, 100, 190));
    }

    [Fact]
    public void CashierCannotCloseDay()
    {
        using var fixture = new ReportFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Reports.CloseDay(cashier.UserId, DateTime.Today, 100, 100));

        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM CashClosings;"));
    }

    [Fact]
    public void DiscountAndNegativeRefundMovementAreReflectedInDailyTotals()
    {
        using var fixture = new ReportFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var sale = fixture.Pos.CompleteCashSale(new CashSaleRequest(
            manager.UserId,
            [new CheckoutLineRequest(product.ProductId, 2, 10)],
            SaleDiscountKes: 5,
            CashTenderedKes: 100));

        Assert.Equal(85, sale.TotalKes);

        using var connection = fixture.OpenConnection();
        using (var refund = connection.CreateCommand())
        {
            refund.CommandText = """
                INSERT INTO Payments (
                    PaymentId, SaleId, Method, Direction, AmountKes, ChangeKes
                )
                VALUES ($paymentId, $saleId, 'cash', 'out', 20, 0);
                """;
            refund.Parameters.AddWithValue("$paymentId", Guid.NewGuid().ToString("D"));
            refund.Parameters.AddWithValue("$saleId", sale.SaleId.ToString("D"));
            refund.ExecuteNonQuery();
        }

        var report = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 50);
        Assert.Equal(100, report.GrossSalesKes);
        Assert.Equal(10, report.LineDiscountKes);
        Assert.Equal(5, report.SaleDiscountKes);
        Assert.Equal(85, report.NetSalesKes);
        Assert.Equal(115, report.CashExpectedKes);
    }

    private sealed class ReportFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosDailyReportTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public ReportFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "report.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Users = new PosStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Pos = Users;
            Reports = new DailyReportStore(_database);
        }

        public string DatabasePath { get; }
        public PosStore Users { get; }
        public ProductCatalogStore Catalog { get; }
        public PosStore Pos { get; }
        public DailyReportStore Reports { get; }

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
