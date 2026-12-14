using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class SaleCorrectionStore
{
    private readonly SqliteDatabase _database;

    public SaleCorrectionStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public SaleCorrectionResult CorrectSale(SaleCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);

        var original = FindOriginalSale(connection, transaction, request.ReceiptNumber);
        if (original is null)
        {
            throw new KeyNotFoundException("No completed sale was found with that receipt number.");
        }

        if (HasExistingCorrection(connection, transaction, original.SaleId))
        {
            throw new InvalidOperationException("This sale has already been voided or returned.");
        }

        var lines = FindOriginalLines(connection, transaction, original.SaleId);
        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var correctionId = Guid.NewGuid();
        var correctionReceiptNumber = CreateCorrectionReceiptNumber(
            connection,
            transaction,
            businessDate);

        using (var correction = connection.CreateCommand())
        {
            correction.Transaction = transaction;
            correction.CommandText = """
                INSERT INTO Sales (
                    SaleId, ReceiptNumber, OccurredUtc, BusinessDate, UserId, DocumentType,
                    OriginalSaleId, Reason, SubtotalKes, LineDiscountKes,
                    SaleDiscountKes, TotalKes
                )
                VALUES (
                    $correctionId, $receiptNumber, $occurredUtc, $businessDate, $userId,
                    $documentType, $originalId, $reason, $subtotal,
                    $lineDiscount, $saleDiscount, $total
                );
                """;
            correction.Parameters.AddWithValue("$correctionId", correctionId.ToString("D"));
            correction.Parameters.AddWithValue("$receiptNumber", correctionReceiptNumber);
            correction.Parameters.AddWithValue("$occurredUtc", now.ToString("O"));
            correction.Parameters.AddWithValue("$businessDate", businessDate);
            correction.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            correction.Parameters.AddWithValue(
                "$documentType",
                request.Type == SaleCorrectionType.Void ? "void" : "return");
            correction.Parameters.AddWithValue("$originalId", original.SaleId.ToString("D"));
            correction.Parameters.AddWithValue("$reason", request.Reason.Trim());
            correction.Parameters.AddWithValue("$subtotal", -original.SubtotalKes);
            correction.Parameters.AddWithValue("$lineDiscount", original.LineDiscountKes);
            correction.Parameters.AddWithValue("$saleDiscount", original.SaleDiscountKes);
            correction.Parameters.AddWithValue("$total", -original.TotalKes);
            correction.ExecuteNonQuery();
        }

        var restockedItems = 0;
        foreach (var line in lines)
        {
            using (var correctionLine = connection.CreateCommand())
            {
                correctionLine.Transaction = transaction;
                correctionLine.CommandText = """
                    INSERT INTO SaleLines (
                        SaleLineId, SaleId, ProductId, ProductNameSnapshot, Quantity,
                        UnitPriceKes, DiscountKes, LineTotalKes
                    )
                    VALUES (
                        $lineId, $saleId, $productId, $name, $quantity,
                        $unitPrice, $discount, $lineTotal
                    );
                    """;
                correctionLine.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
                correctionLine.Parameters.AddWithValue("$saleId", correctionId.ToString("D"));
                correctionLine.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
                correctionLine.Parameters.AddWithValue("$name", line.ProductName);
                correctionLine.Parameters.AddWithValue("$quantity", -line.Quantity);
                correctionLine.Parameters.AddWithValue("$unitPrice", line.UnitPriceKes);
                correctionLine.Parameters.AddWithValue("$discount", line.DiscountKes);
                correctionLine.Parameters.AddWithValue(
                    "$lineTotal",
                    -line.LineTotalKes);
                correctionLine.ExecuteNonQuery();
            }

            using (var restock = connection.CreateCommand())
            {
                restock.Transaction = transaction;
                restock.CommandText = """
                    UPDATE Products
                    SET StockQuantity = StockQuantity + $quantity
                    WHERE ProductId = $productId
                        AND TracksStock = 1
                        AND StockQuantity <= 2147483647 - $quantity;
                    """;
                restock.Parameters.AddWithValue("$quantity", line.Quantity);
                restock.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
                if (restock.ExecuteNonQuery() == 1)
                {
                    restockedItems += line.Quantity;
                }
            }

            using var stockMovement = connection.CreateCommand();
            stockMovement.Transaction = transaction;
            var isTracked = IsTrackedProduct(connection, transaction, line.ProductId);
            if (isTracked)
            {
                stockMovement.CommandText = """
                    INSERT INTO StockMovements (
                        StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                        MovementType, Reason, UserId, SaleId
                    )
                    VALUES (
                        $movementId, $productId, $occurredUtc, $quantity,
                        $movementType, $reason, $userId, $correctionId
                    );
                    """;
                stockMovement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                stockMovement.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
                stockMovement.Parameters.AddWithValue("$occurredUtc", now.ToString("O"));
                stockMovement.Parameters.AddWithValue("$quantity", line.Quantity);
                stockMovement.Parameters.AddWithValue(
                    "$movementType",
                    request.Type == SaleCorrectionType.Void ? "void" : "return");
                stockMovement.Parameters.AddWithValue("$reason", request.Reason.Trim());
                stockMovement.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
                stockMovement.Parameters.AddWithValue("$correctionId", correctionId.ToString("D"));
                stockMovement.ExecuteNonQuery();
            }
        }

        using (var refund = connection.CreateCommand())
        {
            refund.Transaction = transaction;
            refund.CommandText = """
                INSERT INTO Payments (
                    PaymentId, SaleId, Method, Direction, AmountKes, ChangeKes
                )
                VALUES (
                    $paymentId, $correctionId, 'cash', 'out', $amount, 0
                );
                """;
            refund.Parameters.AddWithValue("$paymentId", Guid.NewGuid().ToString("D"));
            refund.Parameters.AddWithValue("$correctionId", correctionId.ToString("D"));
            refund.Parameters.AddWithValue("$amount", original.TotalKes);
            refund.ExecuteNonQuery();
        }

        transaction.Commit();
        return new SaleCorrectionResult(
            correctionId,
            correctionReceiptNumber,
            original.ReceiptNumber,
            request.Type,
            original.TotalKes,
            restockedItems);
    }

    private static void ValidateRequest(SaleCorrectionRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.ReceiptNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
        if (request.Reason.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Reason cannot exceed 300 characters.");
        }
    }

    private static void EnsureManager(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid managerUserId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM Users
            WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new UnauthorizedAccessException("An active manager must void or return a sale.");
        }
    }

    private static OriginalSale? FindOriginalSale(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string receiptNumber)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT SaleId, ReceiptNumber, SubtotalKes, LineDiscountKes,
                SaleDiscountKes, TotalKes
            FROM Sales
            WHERE ReceiptNumber = $receiptNumber
                AND DocumentType = 'sale';
            """;
        command.Parameters.AddWithValue("$receiptNumber", receiptNumber.Trim());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new OriginalSale(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetInt64(4),
            reader.GetInt64(5));
    }

    private static bool HasExistingCorrection(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid originalSaleId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM Sales
            WHERE OriginalSaleId = $originalId
                AND DocumentType IN ('void', 'return')
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$originalId", originalSaleId.ToString("D"));
        return command.ExecuteScalar() is not null;
    }

    private static IReadOnlyList<OriginalLine> FindOriginalLines(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid originalSaleId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT ProductId, ProductNameSnapshot, Quantity,
                UnitPriceKes, DiscountKes, LineTotalKes
            FROM SaleLines
            WHERE SaleId = $saleId;
            """;
        command.Parameters.AddWithValue("$saleId", originalSaleId.ToString("D"));
        var lines = new List<OriginalLine>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(new OriginalLine(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5)));
        }

        return lines;
    }

    private static bool IsTrackedProduct(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT TracksStock FROM Products WHERE ProductId = $productId;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    private static string CreateCorrectionReceiptNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string businessDate)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM Sales WHERE BusinessDate = $businessDate;";
        command.Parameters.AddWithValue("$businessDate", businessDate);
        var sequence = checked(Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) + 1);
        var date = DateTime.ParseExact(
            businessDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None);
        return $"{date:yyyyMMdd}-{sequence:0000}";
    }

    private sealed record OriginalSale(
        Guid SaleId,
        string ReceiptNumber,
        long SubtotalKes,
        long LineDiscountKes,
        long SaleDiscountKes,
        long TotalKes);

    private sealed record OriginalLine(
        Guid ProductId,
        string ProductName,
        int Quantity,
        long UnitPriceKes,
        long DiscountKes,
        long LineTotalKes);
}
