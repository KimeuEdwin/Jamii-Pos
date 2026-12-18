using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class CustomerInvoiceNoteStore
{
    private readonly SqliteDatabase _database;

    public CustomerInvoiceNoteStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<CustomerInvoiceNoteSnapshot> FindNotes(string? query = null, int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Note list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.NoteId
            FROM CustomerInvoiceNotes n
            JOIN SalesDocuments d ON d.DocumentId = n.InvoiceDocumentId
            WHERE $query IS NULL
                OR instr(lower(n.NoteNumber), lower($query)) > 0
                OR instr(lower(d.DocumentNumber), lower($query)) > 0
                OR instr(lower(d.CustomerName), lower($query)) > 0
                OR instr(lower(d.CustomerPhone), lower($query)) > 0
            ORDER BY n.CreatedUtc DESC, n.NoteNumber DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$query",
            string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim());
        command.Parameters.AddWithValue("$limit", limit);

        var ids = new List<Guid>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(Guid.Parse(reader.GetString(0)));
            }
        }

        return ids.Select(id => GetNote(id)
                ?? throw new InvalidDataException($"Customer note {id:D} could not be reloaded."))
            .ToArray();
    }

    public CustomerInvoiceNoteSnapshot? GetNote(Guid noteId)
    {
        using var connection = _database.OpenConnection();
        return ReadNote(connection, transaction: null, noteId);
    }

    public CustomerInvoiceNoteSnapshot Create(CreateCustomerInvoiceNoteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var invoice = ReadInvoiceForNote(connection, transaction, request.InvoiceDocumentId);
        if (invoice.Status != "issued")
        {
            throw new InvalidOperationException("Notes can only be issued against an active final invoice.");
        }

        var totals = ReadInvoiceNoteTotals(connection, transaction, request.InvoiceDocumentId);
        if (request.Type == CustomerInvoiceNoteType.Credit
            && request.AmountKes > checked(invoice.TotalKes + totals.DebitKes - totals.CreditKes))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "The credit note cannot exceed the remaining invoice value after earlier notes.");
        }

        if (request.Type == CustomerInvoiceNoteType.Debit
            && request.ReturnedItems.Count > 0)
        {
            throw new ArgumentException("Only a credit note can record returned goods.", nameof(request));
        }

        var balance = checked(
            invoice.TotalKes + totals.DebitKes - totals.CreditKes - totals.NetPaymentsKes);
        if (balance < 0)
        {
            throw new InvalidDataException("This invoice has a negative balance; review its payment history before issuing a note.");
        }

        var refundAmount = request.Type == CustomerInvoiceNoteType.Credit
            ? Math.Max(0, checked(request.AmountKes - balance))
            : 0;
        if (refundAmount > 0 && !IsRefundMethod(request.RefundMethod))
        {
            throw new ArgumentException(
                "Choose cash, M-Pesa or other as the refund method for the amount due back to the customer.",
                nameof(request));
        }

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using (var closed = connection.CreateCommand())
        {
            closed.Transaction = transaction;
            closed.CommandText = "SELECT 1 FROM CashClosings WHERE BusinessDate = $date;";
            closed.Parameters.AddWithValue("$date", businessDate);
            if (closed.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException(
                    "Today is already closed; issue this customer note on the next open business date.");
            }
        }

        var noteId = Guid.NewGuid();
        var noteNumber = NextNoteNumber(connection, transaction, request.Type, businessDate);
        Guid? refundPaymentId = null;
        if (refundAmount > 0)
        {
            refundPaymentId = Guid.NewGuid();
            using var payment = connection.CreateCommand();
            payment.Transaction = transaction;
            payment.CommandText = """
                INSERT INTO Payments (
                    PaymentId, SaleId, Method, Direction, AmountKes, ChangeKes,
                    OccurredUtc, BusinessDate, UserId, Reference
                )
                VALUES (
                    $paymentId, $saleId, $method, 'out', $amount, 0,
                    $occurredUtc, $businessDate, $userId, $reference
                );
                """;
            payment.Parameters.AddWithValue("$paymentId", refundPaymentId.Value.ToString("D"));
            payment.Parameters.AddWithValue("$saleId", invoice.SaleId.ToString("D"));
            payment.Parameters.AddWithValue("$method", request.RefundMethod!);
            payment.Parameters.AddWithValue("$amount", refundAmount);
            payment.Parameters.AddWithValue("$occurredUtc", now.ToString("O", CultureInfo.InvariantCulture));
            payment.Parameters.AddWithValue("$businessDate", businessDate);
            payment.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            payment.Parameters.AddWithValue("$reference", $"Refund for {noteNumber}");
            payment.ExecuteNonQuery();
        }

        using (var note = connection.CreateCommand())
        {
            note.Transaction = transaction;
            note.CommandText = """
                INSERT INTO CustomerInvoiceNotes (
                    NoteId, NoteNumber, InvoiceDocumentId, NoteType, CreatedUtc,
                    BusinessDate, Reason, AmountKes, RefundAmountKes, RefundMethod,
                    RefundPaymentId, CreatedByUserId
                )
                VALUES (
                    $noteId, $noteNumber, $invoiceId, $type, $createdUtc,
                    $businessDate, $reason, $amount, $refundAmount, $refundMethod,
                    $refundPaymentId, $userId
                );
                """;
            note.Parameters.AddWithValue("$noteId", noteId.ToString("D"));
            note.Parameters.AddWithValue("$noteNumber", noteNumber);
            note.Parameters.AddWithValue("$invoiceId", request.InvoiceDocumentId.ToString("D"));
            note.Parameters.AddWithValue("$type", ToDatabaseType(request.Type));
            note.Parameters.AddWithValue("$createdUtc", now.ToString("O", CultureInfo.InvariantCulture));
            note.Parameters.AddWithValue("$businessDate", businessDate);
            note.Parameters.AddWithValue("$reason", request.Reason.Trim());
            note.Parameters.AddWithValue("$amount", request.AmountKes);
            note.Parameters.AddWithValue("$refundAmount", refundAmount);
            note.Parameters.AddWithValue(
                "$refundMethod",
                refundAmount == 0 ? DBNull.Value : request.RefundMethod!);
            note.Parameters.AddWithValue(
                "$refundPaymentId",
                refundPaymentId is Guid paymentId ? paymentId.ToString("D") : DBNull.Value);
            note.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            note.ExecuteNonQuery();
        }

        foreach (var returnedItem in request.ReturnedItems)
        {
            var line = ReadReturnableInvoiceLine(
                connection,
                transaction,
                request.InvoiceDocumentId,
                returnedItem.InvoiceDocumentLineId);
            if (!line.TracksStock)
            {
                throw new InvalidOperationException(
                    $"{line.ProductName} does not track stock and cannot be returned to Main Store.");
            }

            var previouslyReturned = GetPreviouslyReturnedQuantity(
                connection,
                transaction,
                returnedItem.InvoiceDocumentLineId);
            if (returnedItem.Quantity > line.InvoicedQuantity - previouslyReturned)
            {
                throw new InvalidOperationException(
                    $"Only {line.InvoicedQuantity - previouslyReturned} unit(s) of {line.ProductName} "
                    + "remain available to return from this invoice.");
            }

            using (var lineInsert = connection.CreateCommand())
            {
                lineInsert.Transaction = transaction;
                lineInsert.CommandText = """
                    INSERT INTO CustomerInvoiceNoteLines (
                        NoteLineId, NoteId, InvoiceDocumentLineId, ProductId,
                        ProductNameSnapshot, Quantity
                    )
                    VALUES (
                        $lineId, $noteId, $invoiceLineId, $productId,
                        $productName, $quantity
                    );
                    """;
                lineInsert.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
                lineInsert.Parameters.AddWithValue("$noteId", noteId.ToString("D"));
                lineInsert.Parameters.AddWithValue(
                    "$invoiceLineId",
                    returnedItem.InvoiceDocumentLineId.ToString("D"));
                lineInsert.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
                lineInsert.Parameters.AddWithValue("$productName", line.ProductName);
                lineInsert.Parameters.AddWithValue("$quantity", returnedItem.Quantity);
                lineInsert.ExecuteNonQuery();
            }

            using (var stock = connection.CreateCommand())
            {
                stock.Transaction = transaction;
                stock.CommandText = """
                    UPDATE Products
                    SET StockQuantity = StockQuantity + $quantity
                    WHERE ProductId = $productId
                        AND TracksStock = 1
                        AND StockQuantity <= 2147483647 - $quantity;
                    """;
                stock.Parameters.AddWithValue("$quantity", returnedItem.Quantity);
                stock.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
                if (stock.ExecuteNonQuery() != 1)
                {
                    throw new InvalidOperationException(
                        $"Main Store stock for {line.ProductName} cannot be increased safely.");
                }
            }

            using var movement = connection.CreateCommand();
            movement.Transaction = transaction;
            movement.CommandText = """
                INSERT INTO StockMovements (
                    StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                    MovementType, Reason, UserId, SaleId
                )
                VALUES (
                    $movementId, $productId, $occurredUtc, $quantity,
                    'return', $reason, $userId, $saleId
                );
                """;
            movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
            movement.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
            movement.Parameters.AddWithValue("$occurredUtc", now.ToString("O", CultureInfo.InvariantCulture));
            movement.Parameters.AddWithValue("$quantity", returnedItem.Quantity);
            movement.Parameters.AddWithValue("$reason", $"Customer credit note {noteNumber}: {request.Reason.Trim()}");
            movement.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            movement.Parameters.AddWithValue("$saleId", invoice.SaleId.ToString("D"));
            movement.ExecuteNonQuery();
        }

        transaction.Commit();
        return GetNote(noteId)
            ?? throw new InvalidDataException("The saved customer note could not be reloaded.");
    }

    private static void ValidateRequest(CreateCustomerInvoiceNoteRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.InvoiceDocumentId == Guid.Empty)
        {
            throw new ArgumentException("A manager and final invoice are required.", nameof(request));
        }

        if (!Enum.IsDefined(request.Type))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Choose credit note or debit note.");
        }

        if (request.AmountKes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The note amount must be greater than zero.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
        if (request.Reason.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Reason cannot exceed 300 characters.");
        }

        if (request.ReturnedItems is null)
        {
            throw new ArgumentException("Returned item details are required.", nameof(request));
        }

        if (request.ReturnedItems.Any(item =>
                item.InvoiceDocumentLineId == Guid.Empty || item.Quantity <= 0)
            || request.ReturnedItems.Select(item => item.InvoiceDocumentLineId).Distinct().Count()
                != request.ReturnedItems.Count)
        {
            throw new ArgumentException(
                "Returned items must use unique invoice lines and positive quantities.",
                nameof(request));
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
            throw new UnauthorizedAccessException("An active manager must issue customer invoice notes.");
        }
    }

    private static InvoiceForNote ReadInvoiceForNote(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid invoiceDocumentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT SaleId, DocumentNumber, Status, TotalKes
            FROM SalesDocuments
            WHERE DocumentId = $documentId AND DocumentType = 'invoice';
            """;
        command.Parameters.AddWithValue("$documentId", invoiceDocumentId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("No final invoice was found with that document ID.");
        }

        return new InvoiceForNote(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt64(3));
    }

    private static InvoiceNoteTotals ReadInvoiceNoteTotals(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid invoiceDocumentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                COALESCE((
                    SELECT SUM(CASE WHEN p.Direction = 'in'
                        THEN p.AmountKes - p.ChangeKes
                        ELSE -(p.AmountKes - p.ChangeKes) END)
                    FROM Payments p
                    WHERE p.SaleId = d.SaleId
                        OR p.SaleId IN (
                            SELECT s.SaleId FROM Sales s WHERE s.OriginalSaleId = d.SaleId
                        )
                ), 0),
                COALESCE((
                    SELECT SUM(n.AmountKes) FROM CustomerInvoiceNotes n
                    WHERE n.InvoiceDocumentId = d.DocumentId AND n.NoteType = 'credit'
                ), 0),
                COALESCE((
                    SELECT SUM(n.AmountKes) FROM CustomerInvoiceNotes n
                    WHERE n.InvoiceDocumentId = d.DocumentId AND n.NoteType = 'debit'
                ), 0)
            FROM SalesDocuments d
            WHERE d.DocumentId = $documentId;
            """;
        command.Parameters.AddWithValue("$documentId", invoiceDocumentId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("The invoice could not be reloaded.");
        }

        return new InvoiceNoteTotals(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static ReturnableInvoiceLine ReadReturnableInvoiceLine(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid invoiceDocumentId,
        Guid invoiceDocumentLineId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT l.ProductId, l.ProductNameSnapshot, l.Quantity, p.TracksStock
            FROM SalesDocumentLines l
            JOIN Products p ON p.ProductId = l.ProductId
            WHERE l.DocumentId = $documentId AND l.DocumentLineId = $lineId;
            """;
        command.Parameters.AddWithValue("$documentId", invoiceDocumentId.ToString("D"));
        command.Parameters.AddWithValue("$lineId", invoiceDocumentLineId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("A returned item does not belong to the selected invoice.");
        }

        return new ReturnableInvoiceLine(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetInt32(3) == 1);
    }

    private static int GetPreviouslyReturnedQuantity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid invoiceDocumentLineId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COALESCE(SUM(nl.Quantity), 0)
            FROM CustomerInvoiceNoteLines nl
            JOIN CustomerInvoiceNotes n ON n.NoteId = nl.NoteId
            WHERE nl.InvoiceDocumentLineId = $lineId AND n.NoteType = 'credit';
            """;
        command.Parameters.AddWithValue("$lineId", invoiceDocumentLineId.ToString("D"));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string NextNoteNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CustomerInvoiceNoteType type,
        string businessDate)
    {
        var databaseType = type == CustomerInvoiceNoteType.Credit
            ? "customer_credit_note"
            : "customer_debit_note";
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO AccountDocumentSequences (DocumentType, BusinessYear, LastSequence)
            VALUES ($type, $year, 1)
            ON CONFLICT (DocumentType, BusinessYear)
            DO UPDATE SET LastSequence = LastSequence + 1
            RETURNING LastSequence;
            """;
        command.Parameters.AddWithValue("$type", databaseType);
        command.Parameters.AddWithValue("$year", businessDate[..4]);
        var sequence = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        var prefix = type == CustomerInvoiceNoteType.Credit ? "CN" : "DN";
        return $"{prefix}-{businessDate[..4]}-{sequence:000000}";
    }

    private static CustomerInvoiceNoteSnapshot? ReadNote(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid noteId)
    {
        CustomerInvoiceNoteSnapshot? snapshot;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT n.NoteId, n.NoteNumber, n.InvoiceDocumentId, d.DocumentNumber,
                    n.NoteType, n.CreatedUtc, n.BusinessDate, d.CustomerName,
                    d.CustomerPhone, n.Reason, n.AmountKes, n.RefundAmountKes,
                    n.RefundMethod, u.DisplayName
                FROM CustomerInvoiceNotes n
                JOIN SalesDocuments d ON d.DocumentId = n.InvoiceDocumentId
                JOIN Users u ON u.UserId = n.CreatedByUserId
                WHERE n.NoteId = $noteId;
                """;
            command.Parameters.AddWithValue("$noteId", noteId.ToString("D"));
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            snapshot = new CustomerInvoiceNoteSnapshot(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                Guid.Parse(reader.GetString(2)),
                reader.GetString(3),
                ParseType(reader.GetString(4)),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.GetInt64(10),
                reader.GetInt64(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetString(13),
                []);
        }

        var returnedItems = new List<CustomerInvoiceNoteLineSnapshot>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ProductNameSnapshot, Quantity
                FROM CustomerInvoiceNoteLines
                WHERE NoteId = $noteId
                ORDER BY rowid;
                """;
            command.Parameters.AddWithValue("$noteId", noteId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                returnedItems.Add(new CustomerInvoiceNoteLineSnapshot(
                    reader.GetString(0),
                    reader.GetInt32(1)));
            }
        }

        return snapshot with { ReturnedItems = returnedItems };
    }

    private static bool IsRefundMethod(string? method) =>
        method is "cash" or "M-Pesa" or "other";

    private static string ToDatabaseType(CustomerInvoiceNoteType type) => type switch
    {
        CustomerInvoiceNoteType.Credit => "credit",
        CustomerInvoiceNoteType.Debit => "debit",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static CustomerInvoiceNoteType ParseType(string type) => type switch
    {
        "credit" => CustomerInvoiceNoteType.Credit,
        "debit" => CustomerInvoiceNoteType.Debit,
        _ => throw new InvalidDataException($"Unknown customer note type '{type}'.")
    };

    private sealed record InvoiceForNote(Guid SaleId, string Number, string Status, long TotalKes);
    private sealed record InvoiceNoteTotals(long NetPaymentsKes, long CreditKes, long DebitKes);
    private sealed record ReturnableInvoiceLine(
        Guid ProductId,
        string ProductName,
        int InvoicedQuantity,
        bool TracksStock);
}
