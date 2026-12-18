using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class FinancialStatementStore
{
    private const string CustomerEntriesSql = """
        SELECT d.BusinessDate AS EntryDate, d.CreatedUtc AS EnteredUtc,
            d.DocumentNumber, 'invoice' AS EntryType, 'Final invoice' AS Description,
            d.TotalKes AS AmountKes, d.TotalKes AS BalanceEffectKes,
            NULL AS Method, NULL AS Reference, u.DisplayName AS EnteredByName
        FROM SalesDocuments d
        JOIN Users u ON u.UserId = d.CreatedByUserId
        WHERE d.CustomerId = $accountId AND d.DocumentType = 'invoice'
        UNION ALL
        SELECT correction.BusinessDate, correction.OccurredUtc, correction.ReceiptNumber,
            correction.DocumentType, correction.Reason, -correction.TotalKes,
            correction.TotalKes, NULL, original.ReceiptNumber, u.DisplayName
        FROM Sales correction
        JOIN Sales original ON original.SaleId = correction.OriginalSaleId
        JOIN SalesDocuments d ON d.SaleId = original.SaleId
        JOIN Users u ON u.UserId = correction.UserId
        WHERE d.CustomerId = $accountId AND d.DocumentType = 'invoice'
            AND correction.DocumentType IN ('void', 'return')
        UNION ALL
        SELECT p.BusinessDate, p.OccurredUtc,
            COALESCE(p.Reference, 'PAYMENT'), 'payment',
            CASE p.Direction WHEN 'in' THEN 'Payment received' ELSE 'Refund paid' END,
            CASE p.Direction WHEN 'in' THEN p.AmountKes - p.ChangeKes ELSE p.AmountKes END,
            CASE p.Direction WHEN 'in' THEN -(p.AmountKes - p.ChangeKes) ELSE p.AmountKes END,
            p.Method, p.Reference, COALESCE(u.DisplayName, 'Unknown user')
        FROM Payments p
        JOIN Sales paymentSale ON paymentSale.SaleId = p.SaleId
        JOIN SalesDocuments d ON d.SaleId = paymentSale.SaleId
            OR d.SaleId = paymentSale.OriginalSaleId
        LEFT JOIN Users u ON u.UserId = p.UserId
        WHERE d.CustomerId = $accountId AND d.DocumentType = 'invoice'
        UNION ALL
        SELECT n.BusinessDate, n.CreatedUtc, n.NoteNumber,
            CASE n.NoteType WHEN 'credit' THEN 'credit note' ELSE 'debit note' END,
            n.Reason, n.AmountKes,
            CASE n.NoteType WHEN 'credit' THEN -n.AmountKes ELSE n.AmountKes END,
            NULL, d.DocumentNumber, u.DisplayName
        FROM CustomerInvoiceNotes n
        JOIN SalesDocuments d ON d.DocumentId = n.InvoiceDocumentId
        JOIN Users u ON u.UserId = n.CreatedByUserId
        WHERE d.CustomerId = $accountId
        """;

    private const string SupplierEntriesSql = """
        SELECT b.BillDate AS EntryDate, b.EnteredUtc AS EnteredUtc,
            b.BillNumber AS DocumentNumber, 'bill' AS EntryType,
            COALESCE(b.SupplierInvoiceNumber, 'Supplier bill') AS Description,
            b.AmountKes, b.AmountKes AS BalanceEffectKes,
            NULL AS Method, b.SupplierInvoiceNumber AS Reference, u.DisplayName AS EnteredByName
        FROM SupplierBills b
        JOIN Users u ON u.UserId = b.CreatedByUserId
        WHERE b.SupplierId = $accountId
        UNION ALL
        SELECT p.BusinessDate, p.PaidUtc, p.PaymentNumber, 'payment',
            'Payment to supplier', p.AmountKes, -p.AmountKes,
            p.Method, p.Reference, u.DisplayName
        FROM SupplierPayments p
        JOIN Users u ON u.UserId = p.CreatedByUserId
        WHERE p.SupplierId = $accountId
        UNION ALL
        SELECT n.NoteDate, n.EnteredUtc, n.NoteNumber,
            CASE n.NoteType WHEN 'credit' THEN 'credit note' ELSE 'debit note' END,
            n.Reason, n.AmountKes,
            CASE n.NoteType WHEN 'credit' THEN -n.AmountKes ELSE n.AmountKes END,
            NULL, n.SupplierReference, u.DisplayName
        FROM SupplierAccountNotes n
        JOIN Users u ON u.UserId = n.CreatedByUserId
        WHERE n.SupplierId = $accountId
        """;

    private readonly SqliteDatabase _database;

    public FinancialStatementStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public AccountStatementSnapshot GetCustomerStatement(
        Guid customerId,
        DateOnly fromDate,
        DateOnly toDate)
    {
        ValidateRequest(customerId, fromDate, toDate);
        using var connection = _database.OpenConnection();
        var (name, phone) = ReadCustomer(connection, customerId);
        return ReadAccountStatement(
            connection,
            CustomerEntriesSql,
            customerId,
            name,
            phone,
            fromDate,
            toDate);
    }

    public AccountStatementSnapshot GetSupplierStatement(
        Guid supplierId,
        DateOnly fromDate,
        DateOnly toDate)
    {
        ValidateRequest(supplierId, fromDate, toDate);
        using var connection = _database.OpenConnection();
        var (name, phone) = ReadSupplier(connection, supplierId);
        return ReadAccountStatement(
            connection,
            SupplierEntriesSql,
            supplierId,
            name,
            phone,
            fromDate,
            toDate);
    }

    public ProductStatementSnapshot GetProductStatement(
        Guid productId,
        DateOnly fromDate,
        DateOnly toDate)
    {
        ValidateRequest(productId, fromDate, toDate);
        var startUtc = LocalStartOfDay(fromDate);
        var endUtc = LocalStartOfDay(toDate.AddDays(1));
        using var connection = _database.OpenConnection();

        string productName;
        bool tracksStock;
        int currentStoreQuantity;
        int currentWarehouseQuantity;
        using (var product = connection.CreateCommand())
        {
            product.CommandText = """
                SELECT p.Name, p.TracksStock, p.StockQuantity,
                    COALESCE(w.StockQuantity, 0)
                FROM Products p
                LEFT JOIN WarehouseStock w ON w.ProductId = p.ProductId
                WHERE p.ProductId = $productId;
                """;
            product.Parameters.AddWithValue("$productId", productId.ToString("D"));
            using var reader = product.ExecuteReader();
            if (!reader.Read())
            {
                throw new KeyNotFoundException("The selected product no longer exists.");
            }

            productName = reader.GetString(0);
            tracksStock = reader.GetInt32(1) == 1;
            currentStoreQuantity = reader.GetInt32(2);
            currentWarehouseQuantity = reader.GetInt32(3);
        }

        if (!tracksStock)
        {
            return new ProductStatementSnapshot(
                productId,
                productName,
                fromDate,
                toDate,
                0,
                0,
                0,
                0,
                []);
        }

        var movementsSinceStart = ReadProductMovements(
            connection,
            productId,
            fromUtc: startUtc,
            toUtc: null);
        var openingStore = checked(
            currentStoreQuantity
            - SumQuantity(movementsSinceStart.Where(movement => movement.Location == "Main Store")));
        var openingWarehouse = checked(
            currentWarehouseQuantity
            - SumQuantity(movementsSinceStart.Where(movement => movement.Location == "Warehouse")));
        var movements = movementsSinceStart
            .Where(movement => string.CompareOrdinal(
                movement.OccurredUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                endUtc) < 0)
            .ToArray();

        var storeQuantity = openingStore;
        var warehouseQuantity = openingWarehouse;
        var entries = new List<ProductStatementEntrySnapshot>(movements.Length);
        foreach (var movement in movements)
        {
            if (movement.Location == "Main Store")
            {
                storeQuantity = checked(storeQuantity + movement.QuantityDelta);
            }
            else
            {
                warehouseQuantity = checked(warehouseQuantity + movement.QuantityDelta);
            }

            entries.Add(new ProductStatementEntrySnapshot(
                movement.OccurredUtc,
                movement.Location,
                movement.MovementType,
                movement.Description,
                movement.QuantityDelta,
                storeQuantity,
                warehouseQuantity,
                movement.EnteredByName));
        }

        if (toDate == DateOnly.FromDateTime(DateTime.Today))
        {
            if (storeQuantity != currentStoreQuantity || warehouseQuantity != currentWarehouseQuantity)
            {
                throw new InvalidDataException(
                    $"The movement history for {productName} does not match the current stock totals.");
            }
        }

        return new ProductStatementSnapshot(
            productId,
            productName,
            fromDate,
            toDate,
            openingStore,
            openingWarehouse,
            storeQuantity,
            warehouseQuantity,
            entries);
    }

    private static AccountStatementSnapshot ReadAccountStatement(
        SqliteConnection connection,
        string entriesSql,
        Guid accountId,
        string accountName,
        string? phone,
        DateOnly fromDate,
        DateOnly toDate)
    {
        var from = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        long openingBalance;
        using (var opening = connection.CreateCommand())
        {
            opening.CommandText = $"""
                WITH entries AS ({entriesSql})
                SELECT COALESCE(SUM(BalanceEffectKes), 0)
                FROM entries
                WHERE EntryDate < $fromDate;
                """;
            opening.Parameters.AddWithValue("$accountId", accountId.ToString("D"));
            opening.Parameters.AddWithValue("$fromDate", from);
            openingBalance = Convert.ToInt64(opening.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            WITH entries AS ({entriesSql})
            SELECT EntryDate, EnteredUtc, DocumentNumber, EntryType, Description,
                AmountKes, BalanceEffectKes, Method, Reference, EnteredByName
            FROM entries
            WHERE EntryDate >= $fromDate AND EntryDate <= $toDate
            ORDER BY EntryDate, EnteredUtc, DocumentNumber, EntryType;
            """;
        command.Parameters.AddWithValue("$accountId", accountId.ToString("D"));
        command.Parameters.AddWithValue("$fromDate", from);
        command.Parameters.AddWithValue("$toDate", to);

        var entries = new List<AccountStatementEntrySnapshot>();
        var balance = openingBalance;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var effect = reader.GetInt64(6);
                balance = checked(balance + effect);
                entries.Add(new AccountStatementEntrySnapshot(
                    DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetInt64(5),
                    effect,
                    balance,
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.GetString(9)));
            }
        }

        return new AccountStatementSnapshot(
            accountName,
            phone,
            fromDate,
            toDate,
            openingBalance,
            balance,
            entries);
    }

    private static (string Name, string? Phone) ReadCustomer(
        SqliteConnection connection,
        Guid customerId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name, Phone FROM Customers WHERE CustomerId = $customerId;";
        command.Parameters.AddWithValue("$customerId", customerId.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetString(0), reader.GetString(1))
            : throw new KeyNotFoundException("The selected customer no longer exists.");
    }

    private static (string Name, string? Phone) ReadSupplier(
        SqliteConnection connection,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name, Phone FROM Suppliers WHERE SupplierId = $supplierId;";
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1))
            : throw new KeyNotFoundException("The selected supplier no longer exists.");
    }

    private static IReadOnlyList<ProductMovementRow> ReadProductMovements(
        SqliteConnection connection,
        Guid productId,
        string? fromUtc,
        string? toUtc)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT OccurredUtc, Location, MovementType, Description,
                QuantityDelta, EnteredByName, MovementId
            FROM (
                SELECT m.OccurredUtc, 'Main Store' AS Location, m.MovementType,
                    COALESCE(m.Reason, s.ReceiptNumber, supplier.Name, m.SupplierReference, 'Stock movement')
                        AS Description,
                    m.QuantityDelta, COALESCE(u.DisplayName, 'System') AS EnteredByName,
                    m.StockMovementId AS MovementId
                FROM StockMovements m
                LEFT JOIN Users u ON u.UserId = m.UserId
                LEFT JOIN Sales s ON s.SaleId = m.SaleId
                LEFT JOIN Suppliers supplier ON supplier.SupplierId = m.SupplierId
                WHERE m.ProductId = $productId
                UNION ALL
                SELECT transfer.OccurredUtc, 'Main Store', 'transfer_to_store',
                    COALESCE(transfer.Reference, 'Transferred from Warehouse'),
                    line.Quantity, user.DisplayName, line.TransferLineId
                FROM WarehouseTransferLines line
                JOIN WarehouseTransfers transfer ON transfer.TransferId = line.TransferId
                JOIN Users user ON user.UserId = transfer.UserId
                WHERE line.ProductId = $productId
                UNION ALL
                SELECT movement.OccurredUtc, 'Warehouse', movement.MovementType,
                    COALESCE(supplier.Name, movement.SupplierReference, transfer.Reference,
                        movement.Reason, 'Warehouse movement'),
                    movement.QuantityDelta, user.DisplayName, movement.WarehouseMovementId
                FROM WarehouseMovements movement
                JOIN Users user ON user.UserId = movement.UserId
                LEFT JOIN Suppliers supplier ON supplier.SupplierId = movement.SupplierId
                LEFT JOIN WarehouseTransfers transfer ON transfer.TransferId = movement.TransferId
                WHERE movement.ProductId = $productId
            )
            WHERE ($fromUtc IS NULL OR OccurredUtc >= $fromUtc)
                AND ($toUtc IS NULL OR OccurredUtc < $toUtc)
            ORDER BY OccurredUtc, MovementId;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        command.Parameters.AddWithValue("$fromUtc", fromUtc is null ? DBNull.Value : fromUtc);
        command.Parameters.AddWithValue("$toUtc", toUtc is null ? DBNull.Value : toUtc);

        var movements = new List<ProductMovementRow>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            movements.Add(new ProductMovementRow(
                DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.GetString(6)));
        }

        return movements;
    }

    private static int SumQuantity(IEnumerable<ProductMovementRow> movements) =>
        movements.Aggregate(0, (total, movement) => checked(total + movement.QuantityDelta));

    private static void ValidateRequest(Guid accountId, DateOnly fromDate, DateOnly toDate)
    {
        if (accountId == Guid.Empty)
        {
            throw new ArgumentException("Choose an account or product.");
        }

        if (fromDate == default || toDate == default || toDate < fromDate
            || toDate == DateOnly.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(toDate), "Choose a valid statement date range.");
        }
    }

    private static string LocalStartOfDay(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue)).ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);

    private sealed record ProductMovementRow(
        DateTimeOffset OccurredUtc,
        string Location,
        string MovementType,
        string Description,
        int QuantityDelta,
        string EnteredByName,
        string MovementId);
}
