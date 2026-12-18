using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class SupplierAccountingStore
{
    private readonly SqliteDatabase _database;

    public SupplierAccountingStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<SupplierAccountSnapshot> FindAccounts(string? query = null, int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Supplier list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.SupplierId, s.Name,
                COALESCE((SELECT SUM(b.AmountKes) FROM SupplierBills b
                    WHERE b.SupplierId = s.SupplierId), 0),
                COALESCE((SELECT SUM(n.AmountKes) FROM SupplierAccountNotes n
                    WHERE n.SupplierId = s.SupplierId AND n.NoteType = 'credit'), 0),
                COALESCE((SELECT SUM(n.AmountKes) FROM SupplierAccountNotes n
                    WHERE n.SupplierId = s.SupplierId AND n.NoteType = 'debit'), 0),
                COALESCE((SELECT SUM(p.AmountKes) FROM SupplierPayments p
                    WHERE p.SupplierId = s.SupplierId), 0)
            FROM Suppliers s
            WHERE $query IS NULL OR instr(lower(s.Name), lower($query)) > 0
            ORDER BY s.Name COLLATE NOCASE
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$query",
            string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim());
        command.Parameters.AddWithValue("$limit", limit);

        var accounts = new List<SupplierAccountSnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var bills = reader.GetInt64(2);
            var credits = reader.GetInt64(3);
            var debits = reader.GetInt64(4);
            var payments = reader.GetInt64(5);
            accounts.Add(new SupplierAccountSnapshot(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                bills,
                credits,
                debits,
                payments,
                checked(bills + debits - credits - payments)));
        }

        return accounts;
    }

    public IReadOnlyList<SupplierLedgerEntrySnapshot> GetLedgerEntries(Guid supplierId, int limit = 500)
    {
        if (supplierId == Guid.Empty)
        {
            throw new ArgumentException("Choose a supplier account.", nameof(supplierId));
        }

        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Ledger list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        EnsureSupplierExists(connection, transaction: null, supplierId);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EntryDate, EnteredUtc, DocumentNumber, EntryType, Description,
                Method, AmountKes, BalanceEffectKes, Reference, EnteredByName
            FROM (
                SELECT b.BillDate AS EntryDate, b.EnteredUtc,
                    b.BillNumber AS DocumentNumber, 'bill' AS EntryType,
                    COALESCE(b.SupplierInvoiceNumber, 'Supplier bill') AS Description,
                    NULL AS Method, b.AmountKes, b.AmountKes AS BalanceEffectKes,
                    b.SupplierInvoiceNumber AS Reference, u.DisplayName AS EnteredByName
                FROM SupplierBills b
                JOIN Users u ON u.UserId = b.CreatedByUserId
                WHERE b.SupplierId = $supplierId
                UNION ALL
                SELECT p.BusinessDate, p.PaidUtc, p.PaymentNumber, 'payment',
                    'Payment to supplier', p.Method, p.AmountKes, -p.AmountKes,
                    p.Reference, u.DisplayName
                FROM SupplierPayments p
                JOIN Users u ON u.UserId = p.CreatedByUserId
                WHERE p.SupplierId = $supplierId
                UNION ALL
                SELECT n.NoteDate, n.EnteredUtc, n.NoteNumber,
                    CASE n.NoteType WHEN 'credit' THEN 'credit note' ELSE 'debit note' END,
                    n.Reason, NULL, n.AmountKes,
                    CASE n.NoteType WHEN 'credit' THEN -n.AmountKes ELSE n.AmountKes END,
                    n.SupplierReference, u.DisplayName
                FROM SupplierAccountNotes n
                JOIN Users u ON u.UserId = n.CreatedByUserId
                WHERE n.SupplierId = $supplierId
            )
            ORDER BY EntryDate DESC, EnteredUtc DESC, DocumentNumber DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        command.Parameters.AddWithValue("$limit", limit);

        var entries = new List<SupplierLedgerEntrySnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SupplierLedgerEntrySnapshot(
                DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt64(6),
                reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9)));
        }

        return entries;
    }

    public string CreateBill(CreateSupplierBillRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateBillRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var supplier = GetSupplierName(connection, transaction, request.SupplierId);
        if (request.PurchaseOrderId is Guid purchaseOrderId)
        {
            EnsurePurchaseOrderSupplier(connection, transaction, purchaseOrderId, request.SupplierId);
        }

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var billId = Guid.NewGuid();
        var billNumber = NextDocumentNumber(
            connection,
            transaction,
            "supplier_bill",
            "SB",
            businessDate);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO SupplierBills (
                BillId, BillNumber, SupplierId, SupplierNameSnapshot,
                SupplierInvoiceNumber, BillDate, EnteredUtc, BusinessDate,
                AmountKes, PurchaseOrderId, Notes, CreatedByUserId
            )
            VALUES (
                $billId, $billNumber, $supplierId, $supplierName,
                $supplierInvoiceNumber, $billDate, $enteredUtc, $businessDate,
                $amount, $purchaseOrderId, $notes, $userId
            );
            """;
        command.Parameters.AddWithValue("$billId", billId.ToString("D"));
        command.Parameters.AddWithValue("$billNumber", billNumber);
        command.Parameters.AddWithValue("$supplierId", request.SupplierId.ToString("D"));
        command.Parameters.AddWithValue("$supplierName", supplier);
        command.Parameters.AddWithValue(
            "$supplierInvoiceNumber",
            DbValue(request.SupplierInvoiceNumber));
        command.Parameters.AddWithValue(
            "$billDate",
            request.BillDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$enteredUtc", now.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$businessDate", businessDate);
        command.Parameters.AddWithValue("$amount", request.AmountKes);
        command.Parameters.AddWithValue(
            "$purchaseOrderId",
            request.PurchaseOrderId is Guid orderId ? orderId.ToString("D") : DBNull.Value);
        command.Parameters.AddWithValue("$notes", DbValue(request.Notes));
        command.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
        command.ExecuteNonQuery();

        transaction.Commit();
        return billNumber;
    }

    public string RecordPayment(RecordSupplierPaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePaymentRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var supplier = GetSupplierName(connection, transaction, request.SupplierId);
        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (request.Method == "cash")
        {
            using var closed = connection.CreateCommand();
            closed.Transaction = transaction;
            closed.CommandText = "SELECT 1 FROM CashClosings WHERE BusinessDate = $date;";
            closed.Parameters.AddWithValue("$date", businessDate);
            if (closed.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException(
                    "The cash drawer is already closed for today; record this payment on the next open business date.");
            }
        }

        var paymentId = Guid.NewGuid();
        var paymentNumber = NextDocumentNumber(
            connection,
            transaction,
            "supplier_payment",
            "SP",
            businessDate);
        using (var payment = connection.CreateCommand())
        {
            payment.Transaction = transaction;
            payment.CommandText = """
                INSERT INTO SupplierPayments (
                    PaymentId, PaymentNumber, SupplierId, SupplierNameSnapshot,
                    PaidUtc, BusinessDate, AmountKes, Method, Reference, Notes,
                    CreatedByUserId
                )
                VALUES (
                    $paymentId, $paymentNumber, $supplierId, $supplierName,
                    $paidUtc, $businessDate, $amount, $method, $reference, $notes,
                    $userId
                );
                """;
            payment.Parameters.AddWithValue("$paymentId", paymentId.ToString("D"));
            payment.Parameters.AddWithValue("$paymentNumber", paymentNumber);
            payment.Parameters.AddWithValue("$supplierId", request.SupplierId.ToString("D"));
            payment.Parameters.AddWithValue("$supplierName", supplier);
            payment.Parameters.AddWithValue("$paidUtc", now.ToString("O", CultureInfo.InvariantCulture));
            payment.Parameters.AddWithValue("$businessDate", businessDate);
            payment.Parameters.AddWithValue("$amount", request.AmountKes);
            payment.Parameters.AddWithValue("$method", request.Method);
            payment.Parameters.AddWithValue("$reference", DbValue(request.Reference));
            payment.Parameters.AddWithValue("$notes", DbValue(request.Notes));
            payment.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            payment.ExecuteNonQuery();
        }

        if (request.Method == "cash")
        {
            using var outflow = connection.CreateCommand();
            outflow.Transaction = transaction;
            outflow.CommandText = """
                INSERT INTO CashDrawerOutflows (
                    OutflowId, SupplierPaymentId, OccurredUtc, BusinessDate,
                    AmountKes, Reason, UserId
                )
                VALUES (
                    $outflowId, $paymentId, $occurredUtc, $businessDate,
                    $amount, $reason, $userId
                );
                """;
            outflow.Parameters.AddWithValue("$outflowId", Guid.NewGuid().ToString("D"));
            outflow.Parameters.AddWithValue("$paymentId", paymentId.ToString("D"));
            outflow.Parameters.AddWithValue("$occurredUtc", now.ToString("O", CultureInfo.InvariantCulture));
            outflow.Parameters.AddWithValue("$businessDate", businessDate);
            outflow.Parameters.AddWithValue("$amount", request.AmountKes);
            outflow.Parameters.AddWithValue("$reason", $"Supplier payment {paymentNumber}");
            outflow.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            outflow.ExecuteNonQuery();
        }

        transaction.Commit();
        return paymentNumber;
    }

    public string CreateNote(CreateSupplierAccountNoteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateNoteRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var supplier = GetSupplierName(connection, transaction, request.SupplierId);
        if (request.RelatedBillId is Guid billId)
        {
            EnsureBillSupplier(connection, transaction, billId, request.SupplierId);
        }

        if (request.SupplierReturnId is Guid returnId)
        {
            EnsureSupplierReturn(connection, transaction, returnId, request.SupplierId);
        }

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var noteType = request.Type == SupplierAccountNoteType.Credit ? "credit" : "debit";
        var documentType = request.Type == SupplierAccountNoteType.Credit
            ? "supplier_credit_note"
            : "supplier_debit_note";
        var prefix = request.Type == SupplierAccountNoteType.Credit ? "SCN" : "SDN";
        var noteNumber = NextDocumentNumber(
            connection,
            transaction,
            documentType,
            prefix,
            businessDate);
        using var note = connection.CreateCommand();
        note.Transaction = transaction;
        note.CommandText = """
            INSERT INTO SupplierAccountNotes (
                AccountNoteId, NoteNumber, SupplierId, SupplierNameSnapshot,
                NoteType, SupplierReference, NoteDate, EnteredUtc, BusinessDate,
                AmountKes, Reason, RelatedBillId, SupplierReturnId, CreatedByUserId
            )
            VALUES (
                $noteId, $noteNumber, $supplierId, $supplierName,
                $noteType, $supplierReference, $noteDate, $enteredUtc, $businessDate,
                $amount, $reason, $billId, $returnId, $userId
            );
            """;
        note.Parameters.AddWithValue("$noteId", Guid.NewGuid().ToString("D"));
        note.Parameters.AddWithValue("$noteNumber", noteNumber);
        note.Parameters.AddWithValue("$supplierId", request.SupplierId.ToString("D"));
        note.Parameters.AddWithValue("$supplierName", supplier);
        note.Parameters.AddWithValue("$noteType", noteType);
        note.Parameters.AddWithValue("$supplierReference", DbValue(request.SupplierReference));
        note.Parameters.AddWithValue(
            "$noteDate",
            request.NoteDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        note.Parameters.AddWithValue("$enteredUtc", now.ToString("O", CultureInfo.InvariantCulture));
        note.Parameters.AddWithValue("$businessDate", businessDate);
        note.Parameters.AddWithValue("$amount", request.AmountKes);
        note.Parameters.AddWithValue("$reason", request.Reason.Trim());
        note.Parameters.AddWithValue("$billId", DbGuid(request.RelatedBillId));
        note.Parameters.AddWithValue("$returnId", DbGuid(request.SupplierReturnId));
        note.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
        note.ExecuteNonQuery();

        transaction.Commit();
        return noteNumber;
    }

    private static void ValidateBillRequest(CreateSupplierBillRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.SupplierId == Guid.Empty)
        {
            throw new ArgumentException("A manager and supplier are required.", nameof(request));
        }

        if (request.AmountKes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier bill amount must be greater than zero.");
        }

        if (request.BillDate == default || request.BillDate > DateOnly.FromDateTime(DateTime.Today))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Bill date must be today or earlier.");
        }

        if (request.SupplierInvoiceNumber?.Trim().Length > 100 || request.Notes?.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier bill details are too long.");
        }
    }

    private static void ValidatePaymentRequest(RecordSupplierPaymentRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.SupplierId == Guid.Empty)
        {
            throw new ArgumentException("A manager and supplier are required.", nameof(request));
        }

        if (request.AmountKes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier payment must be greater than zero.");
        }

        if (request.Method is not ("cash" or "M-Pesa" or "bank transfer" or "other"))
        {
            throw new ArgumentException(
                "Choose cash, M-Pesa, bank transfer or other as the supplier payment method.",
                nameof(request));
        }

        if (request.Reference?.Trim().Length > 100 || request.Notes?.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier payment details are too long.");
        }
    }

    private static void ValidateNoteRequest(CreateSupplierAccountNoteRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.SupplierId == Guid.Empty)
        {
            throw new ArgumentException("A manager and supplier are required.", nameof(request));
        }

        if (!Enum.IsDefined(request.Type))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Choose a supplier credit or debit note.");
        }

        if (request.AmountKes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier note amount must be greater than zero.");
        }

        if (request.NoteDate == default || request.NoteDate > DateOnly.FromDateTime(DateTime.Today))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Note date must be today or earlier.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
        if (request.Reason.Trim().Length > 300 || request.SupplierReference?.Trim().Length > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier note details are too long.");
        }

        if (request.RelatedBillId == Guid.Empty || request.SupplierReturnId == Guid.Empty)
        {
            throw new ArgumentException("Related document IDs must be selected or left blank.", nameof(request));
        }

        if (request.RelatedBillId is not null && request.SupplierReturnId is not null)
        {
            throw new ArgumentException(
                "Link a supplier note to a bill or a goods return note, not both.",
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
            throw new UnauthorizedAccessException("An active manager must update supplier accounts.");
        }
    }

    private static string GetSupplierName(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Name FROM Suppliers WHERE SupplierId = $supplierId;";
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        return command.ExecuteScalar() as string
            ?? throw new KeyNotFoundException("The selected supplier could not be found.");
    }

    private static void EnsureSupplierExists(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM Suppliers WHERE SupplierId = $supplierId;";
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new KeyNotFoundException("The selected supplier could not be found.");
        }
    }

    private static void EnsurePurchaseOrderSupplier(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid purchaseOrderId,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM PurchaseOrders
            WHERE PurchaseOrderId = $orderId AND SupplierId = $supplierId;
            """;
        command.Parameters.AddWithValue("$orderId", purchaseOrderId.ToString("D"));
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new ArgumentException("The purchase order does not belong to the selected supplier.");
        }
    }

    private static void EnsureBillSupplier(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid billId,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM SupplierBills
            WHERE BillId = $billId AND SupplierId = $supplierId;
            """;
        command.Parameters.AddWithValue("$billId", billId.ToString("D"));
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new ArgumentException("The selected supplier bill does not belong to this supplier.");
        }
    }

    private static void EnsureSupplierReturn(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid returnId,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM SupplierReturns
            WHERE SupplierReturnId = $returnId
                AND SupplierId = $supplierId
                AND Status = 'posted';
            """;
        command.Parameters.AddWithValue("$returnId", returnId.ToString("D"));
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new ArgumentException(
                "The selected goods return note must be posted and belong to this supplier.");
        }
    }

    private static string NextDocumentNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string documentType,
        string prefix,
        string businessDate)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO AccountDocumentSequences (DocumentType, BusinessYear, LastSequence)
            VALUES ($type, $year, 1)
            ON CONFLICT (DocumentType, BusinessYear)
            DO UPDATE SET LastSequence = LastSequence + 1
            RETURNING LastSequence;
            """;
        command.Parameters.AddWithValue("$type", documentType);
        command.Parameters.AddWithValue("$year", businessDate[..4]);
        var sequence = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return $"{prefix}-{businessDate[..4]}-{sequence:000000}";
    }

    private static object DbValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static object DbGuid(Guid? value) =>
        value is Guid id ? id.ToString("D") : DBNull.Value;
}
