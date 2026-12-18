using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class CashBankingTests
{
    [Fact]
    public void BankingRecordIsAuditedButDoesNotChangeSalesOrExpectedDrawerCash()
    {
        using var fixture = new BankingFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var date = DateOnly.FromDateTime(DateTime.Today);
        var reportBefore = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 500);

        var banking = fixture.Bankings.Record(new CreateCashBankingRequest(
            manager.UserId,
            date,
            "Equity · Shop account",
            1200,
            "SLIP-102",
            "Cash deposit"));

        var reportAfter = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 500);
        var saved = Assert.Single(fixture.Bankings.Find(date));
        Assert.StartsWith($"BK-{DateTime.Today:yyyy}-", banking.BankingNumber);
        Assert.Equal("SLIP-102", saved.DepositReference);
        Assert.Equal("Manager", saved.RecordedByName);
        Assert.Equal(1200, saved.AmountKes);
        Assert.Equal(reportBefore.CashExpectedKes, reportAfter.CashExpectedKes);
        Assert.Equal(reportBefore.NetSalesKes, reportAfter.NetSalesKes);
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM CashDrawerOutflows;"));
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM CashBankings;"));
    }

    [Fact]
    public void CashierCannotRecordBankingsAndInvalidAmountDoesNotCreateEntry()
    {
        using var fixture = new BankingFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var date = DateOnly.FromDateTime(DateTime.Today);

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Bankings.Record(new CreateCashBankingRequest(
                cashier.UserId,
                date,
                "Equity · Shop account",
                300,
                null,
                null)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            fixture.Bankings.Record(new CreateCashBankingRequest(
                manager.UserId,
                date,
                "Equity · Shop account",
                0,
                null,
                null)));

        Assert.Empty(fixture.Bankings.Find(date));
    }

    private sealed class BankingFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosCashBankingTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public BankingFixture()
        {
            Directory.CreateDirectory(_directory);
            _database = new SqliteDatabase(Path.Combine(_directory, "bankings.db"));
            _database.Initialize();
            Users = new PosStore(_database);
            Bankings = new CashBankingStore(_database);
            Reports = new DailyReportStore(_database);
        }

        public PosStore Users { get; }
        public CashBankingStore Bankings { get; }
        public DailyReportStore Reports { get; }

        public int ReadInt32(string sql)
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = _database.DatabasePath }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }
}
