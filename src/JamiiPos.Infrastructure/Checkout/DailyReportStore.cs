using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class DailyReportStore
{
    private readonly SqliteDatabase _database;

    public DailyReportStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public DailySalesReport GetReport(DateTime businessDate) =>
        BuildReport(businessDate, openingFloatKes: 0);

    public DailySalesReport GetReportWithOpeningFloat(DateTime businessDate, long openingFloatKes)
    {
        if (openingFloatKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(openingFloatKes), "Opening float cannot be negative.");
        }

        return BuildReport(businessDate, openingFloatKes);
    }

    private DailySalesReport BuildReport(DateTime businessDate, long openingFloatKes)
    {
        var date = businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var connection = _database.OpenConnection();

        long grossSales;
        long lineDiscount;
        long saleDiscount;
        int saleCount;
        using (var totals = connection.CreateCommand())
        {
            totals.CommandText = """
                SELECT
                    COALESCE(SUM(SubtotalKes), 0),
                    COALESCE(SUM(CASE WHEN DocumentType = 'sale'
                        THEN LineDiscountKes ELSE -LineDiscountKes END), 0),
                    COALESCE(SUM(CASE WHEN DocumentType = 'sale'
                        THEN SaleDiscountKes ELSE -SaleDiscountKes END), 0),
                    COALESCE(SUM(CASE WHEN DocumentType = 'sale' THEN 1 ELSE 0 END), 0)
                FROM Sales
                WHERE BusinessDate = $businessDate
                    AND DocumentType IN ('sale', 'void', 'return');
                """;
            totals.Parameters.AddWithValue("$businessDate", date);
            using var reader = totals.ExecuteReader();
            reader.Read();
            grossSales = reader.GetInt64(0);
            lineDiscount = reader.GetInt64(1);
            saleDiscount = reader.GetInt64(2);
            saleCount = reader.GetInt32(3);
        }

        var netSales = grossSales - lineDiscount - saleDiscount;
        var customerCredits = GetCustomerNoteTotal(connection, date, "credit");
        var customerDebits = GetCustomerNoteTotal(connection, date, "debit");
        netSales = checked(netSales + customerDebits - customerCredits);
        var categorySales = new List<CategorySalesSummary>();
        using (var categories = connection.CreateCommand())
        {
            categories.CommandText = """
                SELECT p.Category,
                    COALESCE(SUM(sl.LineTotalKes), 0)
                FROM SaleLines sl
                JOIN Sales s ON s.SaleId = sl.SaleId
                JOIN Products p ON p.ProductId = sl.ProductId
                WHERE s.BusinessDate = $businessDate
                    AND s.DocumentType IN ('sale', 'void', 'return')
                GROUP BY p.Category
                HAVING SUM(sl.LineTotalKes) != 0
                ORDER BY SUM(sl.LineTotalKes) DESC, p.Category;
                """;
            categories.Parameters.AddWithValue("$businessDate", date);
            using var reader = categories.ExecuteReader();
            while (reader.Read())
            {
                categorySales.Add(new CategorySalesSummary(reader.GetString(0), reader.GetInt64(1)));
            }
        }

        var topItems = new List<TopSellingItemSummary>();
        using (var top = connection.CreateCommand())
        {
            top.CommandText = """
                SELECT sl.ProductId,
                    sl.ProductNameSnapshot,
                    SUM(sl.Quantity),
                    SUM(sl.LineTotalKes)
                FROM SaleLines sl
                JOIN Sales s ON s.SaleId = sl.SaleId
                WHERE s.BusinessDate = $businessDate
                    AND s.DocumentType IN ('sale', 'void', 'return')
                GROUP BY sl.ProductId, sl.ProductNameSnapshot
                HAVING SUM(sl.Quantity) > 0
                ORDER BY SUM(sl.Quantity) DESC, SUM(sl.LineTotalKes) DESC
                LIMIT 10;
                """;
            top.Parameters.AddWithValue("$businessDate", date);
            using var reader = top.ExecuteReader();
            while (reader.Read())
            {
                topItems.Add(new TopSellingItemSummary(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt64(3)));
            }
        }

        var existingClosing = FindClosing(connection, date);
        var cashExpected = existingClosing?.ExpectedCashKes
            ?? CalculateCashExpected(connection, date, openingFloatKes);

        return new DailySalesReport(
            date,
            grossSales,
            lineDiscount,
            saleDiscount,
            customerCredits,
            customerDebits,
            netSales,
            saleCount,
            cashExpected,
            categorySales,
            topItems,
            existingClosing);
    }

    public CashClosingSnapshot CloseDay(
        Guid managerUserId,
        DateTime businessDate,
        long openingFloatKes,
        long countedCashKes)
    {
        if (managerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required to close the day.", nameof(managerUserId));
        }

        if (openingFloatKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(openingFloatKes), "Opening float cannot be negative.");
        }

        if (countedCashKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(countedCashKes), "Counted cash cannot be negative.");
        }

        var date = businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var manager = connection.CreateCommand())
        {
            manager.Transaction = transaction;
            manager.CommandText = """
                SELECT 1 FROM Users
                WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
                """;
            manager.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            if (manager.ExecuteScalar() is null)
            {
                throw new UnauthorizedAccessException("An active manager must close the day.");
            }
        }

        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = """
                SELECT 1 FROM CashClosings WHERE BusinessDate = $businessDate;
                """;
            existing.Parameters.AddWithValue("$businessDate", date);
            if (existing.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException("This business date has already been closed.");
            }
        }

        var expected = CalculateCashExpected(connection, date, openingFloatKes);
        var difference = countedCashKes - expected;
        var closingId = Guid.NewGuid();
        var closedUtc = DateTimeOffset.UtcNow;
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO CashClosings (
                    CashClosingId, BusinessDate, OpeningFloatKes, ExpectedCashKes,
                    CountedCashKes, DifferenceKes, ClosedUtc, ClosedByUserId
                )
                VALUES (
                    $closingId, $businessDate, $openingFloat, $expected,
                    $counted, $difference, $closedUtc, $userId
                );
                """;
            insert.Parameters.AddWithValue("$closingId", closingId.ToString("D"));
            insert.Parameters.AddWithValue("$businessDate", date);
            insert.Parameters.AddWithValue("$openingFloat", openingFloatKes);
            insert.Parameters.AddWithValue("$expected", expected);
            insert.Parameters.AddWithValue("$counted", countedCashKes);
            insert.Parameters.AddWithValue("$difference", difference);
            insert.Parameters.AddWithValue("$closedUtc", closedUtc.ToString("O"));
            insert.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        var closing = FindClosing(connection, date)
            ?? throw new InvalidDataException("The saved cash close could not be reloaded.");
        return closing;
    }

    private static long CalculateCashExpected(
        SqliteConnection connection,
        string businessDate,
        long openingFloatKes)
    {
        long cashTendered = 0;
        long changeGiven = 0;
        long cashRefunds = 0;
        using (var payments = connection.CreateCommand())
        {
            payments.CommandText = """
                SELECT p.Direction, p.AmountKes, p.ChangeKes
                FROM Payments p
                JOIN Sales s ON s.SaleId = p.SaleId
                WHERE COALESCE(NULLIF(p.BusinessDate, ''), s.BusinessDate) = $businessDate
                    AND p.Method = 'cash';
                """;
            payments.Parameters.AddWithValue("$businessDate", businessDate);
            using var reader = payments.ExecuteReader();
            while (reader.Read())
            {
                var direction = reader.GetString(0);
                var amount = reader.GetInt64(1);
                var change = reader.GetInt64(2);
                if (direction == "in")
                {
                    cashTendered = checked(cashTendered + amount);
                    changeGiven = checked(changeGiven + change);
                }
                else
                {
                    cashRefunds = checked(cashRefunds + amount);
                }
            }
        }

        var expected = checked(openingFloatKes + cashTendered - changeGiven - cashRefunds);
        using (var outflows = connection.CreateCommand())
        {
            outflows.CommandText = """
                SELECT COALESCE(SUM(AmountKes), 0)
                FROM CashDrawerOutflows
                WHERE BusinessDate = $businessDate;
                """;
            outflows.Parameters.AddWithValue("$businessDate", businessDate);
            expected = checked(expected - Convert.ToInt64(
                outflows.ExecuteScalar(),
                CultureInfo.InvariantCulture));
        }

        return expected < 0
            ? throw new InvalidOperationException("Cash drawer calculation produced a negative amount.")
            : expected;
    }

    private static long GetCustomerNoteTotal(
        SqliteConnection connection,
        string businessDate,
        string noteType)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(SUM(AmountKes), 0)
            FROM CustomerInvoiceNotes
            WHERE BusinessDate = $businessDate AND NoteType = $noteType;
            """;
        command.Parameters.AddWithValue("$businessDate", businessDate);
        command.Parameters.AddWithValue("$noteType", noteType);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static CashClosingSnapshot? FindClosing(SqliteConnection connection, string businessDate)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT cc.OpeningFloatKes, cc.ExpectedCashKes, cc.CountedCashKes,
                cc.DifferenceKes, cc.ClosedUtc, u.DisplayName
            FROM CashClosings cc
            JOIN Users u ON u.UserId = cc.ClosedByUserId
            WHERE cc.BusinessDate = $businessDate;
            """;
        command.Parameters.AddWithValue("$businessDate", businessDate);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new CashClosingSnapshot(
            businessDate,
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            reader.GetString(5));
    }
}
