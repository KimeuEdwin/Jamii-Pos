using System.Globalization;
using JamiiPos.Domain.Calculations;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class SalesDocumentStore : ISalesDocumentStore
{
    private readonly SqliteDatabase _database;

    public SalesDocumentStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public SalesDocumentSnapshot Create(CreateSalesDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureActiveUser(connection, transaction, request.UserId);

        var preparedLines = new List<PreparedLine>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            var product = ReadProduct(connection, transaction, line.ProductId);
            if (product is null)
            {
                throw new InvalidOperationException("A product in this document is no longer available.");
            }

            if (request.Type == SalesDocumentType.Invoice
                && product.TracksStock
                && line.Quantity > product.StockQuantity)
            {
                throw new InvalidOperationException($"There is not enough stock for {product.Name}.");
            }

            var lineSubtotal = checked((long)line.Quantity * product.SellingPriceKes);
            if (line.DiscountKes < 0 || line.DiscountKes > lineSubtotal)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    $"The discount for {product.Name} is invalid.");
            }

            preparedLines.Add(new PreparedLine(product, line.Quantity, line.DiscountKes));
        }

        var totals = SaleCalculator.Calculate(
            preparedLines.Select(line =>
                new SaleLineInput(line.Quantity, line.Product.SellingPriceKes, line.DiscountKes)),
            request.SaleDiscountKes);

        if (request.Type == SalesDocumentType.Invoice && totals.TotalKes <= 0)
        {
            throw new InvalidOperationException("A final invoice total must be greater than zero.");
        }

        if (request.InitialPaymentKes < 0 || request.InitialPaymentKes > totals.TotalKes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "The initial payment must be between zero and the invoice total.");
        }

        if (request.Type != SalesDocumentType.Invoice && request.InitialPaymentKes != 0)
        {
            throw new ArgumentException(
                "Only a final invoice can receive a payment.",
                nameof(request));
        }

        if (request.InitialPaymentKes > 0
            && !IsPaymentMethod(request.InitialPaymentMethod))
        {
            throw new ArgumentException(
                "Choose cash, M-Pesa or other for the initial payment.",
                nameof(request));
        }

        var threshold = GetManagerDiscountThreshold(connection, transaction);
        if (checked(totals.LineDiscountKes + totals.SaleDiscountKes) > threshold)
        {
            if (request.ManagerApproverUserId is not Guid approverId
                || string.IsNullOrWhiteSpace(request.ManagerApproverPin))
            {
                throw new UnauthorizedAccessException("A manager PIN is required for this discount.");
            }

            PosStore.EnsureManagerPin(
                connection,
                transaction,
                approverId,
                request.ManagerApproverPin);
        }

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var customerId = CustomerDirectoryStore.EnsureForInvoice(
            connection,
            transaction,
            request.CustomerId,
            request.CustomerName,
            request.CustomerPhone,
            request.CustomerAddress,
            request.UserId,
            now);
        var documentNumber = CreateDocumentNumber(
            connection,
            transaction,
            request.Type,
            businessDate);
        var documentId = Guid.NewGuid();
        Guid? saleId = null;
        if (request.Type == SalesDocumentType.Invoice)
        {
            saleId = Guid.NewGuid();
            InsertInvoiceSale(
                connection,
                transaction,
                saleId.Value,
                documentNumber,
                request.UserId,
                businessDate,
                now,
                totals);
        }

        using (var document = connection.CreateCommand())
        {
            document.Transaction = transaction;
            document.CommandText = """
                INSERT INTO SalesDocuments (
                    DocumentId, DocumentNumber, DocumentType, CreatedUtc, BusinessDate,
                    CreatedByUserId, CustomerName, CustomerPhone, CustomerAddress,
                    DueDate, Notes, SubtotalKes, LineDiscountKes, SaleDiscountKes,
                    TotalKes, SaleId, CustomerId
                )
                VALUES (
                    $documentId, $documentNumber, $documentType, $createdUtc, $businessDate,
                    $userId, $customerName, $customerPhone, $customerAddress,
                    $dueDate, $notes, $subtotal, $lineDiscount, $saleDiscount,
                    $total, $saleId, $customerId
                );
                """;
            document.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
            document.Parameters.AddWithValue("$documentNumber", documentNumber);
            document.Parameters.AddWithValue("$documentType", ToDatabaseType(request.Type));
            document.Parameters.AddWithValue("$createdUtc", now.ToString("O"));
            document.Parameters.AddWithValue("$businessDate", businessDate);
            document.Parameters.AddWithValue("$userId", request.UserId.ToString("D"));
            document.Parameters.AddWithValue("$customerName", request.CustomerName.Trim());
            document.Parameters.AddWithValue("$customerPhone", request.CustomerPhone.Trim());
            document.Parameters.AddWithValue(
                "$customerAddress",
                DbValue(request.CustomerAddress));
            document.Parameters.AddWithValue(
                "$dueDate",
                request.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
            document.Parameters.AddWithValue("$notes", DbValue(request.Notes));
            document.Parameters.AddWithValue("$subtotal", totals.SubtotalKes);
            document.Parameters.AddWithValue("$lineDiscount", totals.LineDiscountKes);
            document.Parameters.AddWithValue("$saleDiscount", totals.SaleDiscountKes);
            document.Parameters.AddWithValue("$total", totals.TotalKes);
            document.Parameters.AddWithValue(
                "$saleId",
                saleId?.ToString("D") ?? (object)DBNull.Value);
            document.Parameters.AddWithValue("$customerId", customerId.ToString("D"));
            document.ExecuteNonQuery();
        }

        foreach (var line in preparedLines)
        {
            var lineTotal = checked(
                (long)line.Quantity * line.Product.SellingPriceKes - line.DiscountKes);
            InsertDocumentLine(
                connection,
                transaction,
                documentId,
                line.Product,
                line.Quantity,
                line.DiscountKes,
                lineTotal);

            if (saleId is Guid invoiceSaleId)
            {
                InsertSaleLine(
                    connection,
                    transaction,
                    invoiceSaleId,
                    line.Product,
                    line.Quantity,
                    line.DiscountKes,
                    lineTotal);
                RecordInvoiceStockMovement(
                    connection,
                    transaction,
                    invoiceSaleId,
                    request.UserId,
                    line,
                    now);
            }
        }

        if (saleId is Guid paidSaleId && request.InitialPaymentKes > 0)
        {
            InsertPayment(
                connection,
                transaction,
                paidSaleId,
                request.UserId,
                request.InitialPaymentMethod!,
                request.InitialPaymentKes,
                null,
                now,
                businessDate);
        }

        transaction.Commit();
        return GetDocument(documentId)
            ?? throw new InvalidDataException("The saved document could not be reloaded.");
    }

    public IReadOnlyList<SalesDocumentSnapshot> FindDocuments(
        string? query = null,
        SalesDocumentType? type = null,
        int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Document list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.DocumentId
            FROM SalesDocuments d
            WHERE ($query IS NULL
                    OR instr(lower(d.DocumentNumber), lower($query)) > 0
                    OR instr(lower(d.CustomerName), lower($query)) > 0
                    OR instr(lower(d.CustomerPhone), lower($query)) > 0)
                AND ($documentType IS NULL OR d.DocumentType = $documentType)
            ORDER BY d.CreatedUtc DESC, d.DocumentNumber DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$query",
            string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim());
        command.Parameters.AddWithValue(
            "$documentType",
            type is null ? DBNull.Value : ToDatabaseType(type.Value));
        command.Parameters.AddWithValue("$limit", limit);

        var ids = new List<Guid>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(Guid.Parse(reader.GetString(0)));
            }
        }

        return ids.Select(id =>
                GetDocument(id)
                ?? throw new InvalidDataException($"Document {id:D} could not be reloaded."))
            .ToList();
    }

    public SalesDocumentSnapshot? GetDocument(Guid documentId)
    {
        using var connection = _database.OpenConnection();
        return ReadDocument(connection, transaction: null, documentId);
    }

    public SalesDocumentSnapshot RecordPayment(RecordInvoicePaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.UserId == Guid.Empty || request.DocumentId == Guid.Empty)
        {
            throw new ArgumentException("A signed-in user and invoice are required.", nameof(request));
        }

        if (request.AmountKes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Payment must be greater than zero.");
        }

        if (!IsPaymentMethod(request.Method))
        {
            throw new ArgumentException("Choose cash, M-Pesa or other as the payment method.", nameof(request));
        }

        if (request.Reference?.Trim().Length > 80)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Payment reference cannot exceed 80 characters.");
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureActiveUser(connection, transaction, request.UserId);

        Guid saleId;
        long balance;
        string status;
        using (var invoice = connection.CreateCommand())
        {
            invoice.Transaction = transaction;
            invoice.CommandText = """
                SELECT d.SaleId, d.Status, d.TotalKes
                    + COALESCE((
                        SELECT SUM(n.AmountKes) FROM CustomerInvoiceNotes n
                        WHERE n.InvoiceDocumentId = d.DocumentId AND n.NoteType = 'debit'
                    ), 0)
                    - COALESCE((
                        SELECT SUM(n.AmountKes) FROM CustomerInvoiceNotes n
                        WHERE n.InvoiceDocumentId = d.DocumentId AND n.NoteType = 'credit'
                    ), 0)
                    - COALESCE(SUM(
                        CASE WHEN p.Direction = 'in'
                            THEN p.AmountKes - p.ChangeKes
                            ELSE -(p.AmountKes - p.ChangeKes)
                        END
                    ), 0)
                FROM SalesDocuments d
                LEFT JOIN Payments p ON p.SaleId = d.SaleId
                WHERE d.DocumentId = $documentId
                    AND d.DocumentType = 'invoice'
                GROUP BY d.DocumentId;
                """;
            invoice.Parameters.AddWithValue("$documentId", request.DocumentId.ToString("D"));
            using var reader = invoice.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0))
            {
                throw new KeyNotFoundException("No final invoice was found with that document ID.");
            }

            saleId = Guid.Parse(reader.GetString(0));
            status = reader.GetString(1);
            balance = reader.GetInt64(2);
        }

        if (status != "issued")
        {
            throw new InvalidOperationException("This invoice has already been corrected.");
        }

        if (balance <= 0)
        {
            throw new InvalidOperationException("This invoice is already fully paid.");
        }

        if (request.AmountKes > balance)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Payment cannot be more than the remaining invoice balance.");
        }

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        InsertPayment(
            connection,
            transaction,
            saleId,
            request.UserId,
            request.Method,
            request.AmountKes,
            request.Reference,
            now,
            businessDate);
        transaction.Commit();

        return GetDocument(request.DocumentId)
            ?? throw new InvalidDataException("The invoice could not be reloaded after payment.");
    }

    private static void InsertInvoiceSale(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid saleId,
        string documentNumber,
        Guid userId,
        string businessDate,
        DateTimeOffset occurredUtc,
        SaleTotals totals)
    {
        using var sale = connection.CreateCommand();
        sale.Transaction = transaction;
        sale.CommandText = """
            INSERT INTO Sales (
                SaleId, ReceiptNumber, OccurredUtc, BusinessDate, UserId, DocumentType,
                SubtotalKes, LineDiscountKes, SaleDiscountKes, TotalKes
            )
            VALUES (
                $saleId, $documentNumber, $occurredUtc, $businessDate, $userId, 'sale',
                $subtotal, $lineDiscount, $saleDiscount, $total
            );
            """;
        sale.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
        sale.Parameters.AddWithValue("$documentNumber", documentNumber);
        sale.Parameters.AddWithValue("$occurredUtc", occurredUtc.ToString("O"));
        sale.Parameters.AddWithValue("$businessDate", businessDate);
        sale.Parameters.AddWithValue("$userId", userId.ToString("D"));
        sale.Parameters.AddWithValue("$subtotal", totals.SubtotalKes);
        sale.Parameters.AddWithValue("$lineDiscount", totals.LineDiscountKes);
        sale.Parameters.AddWithValue("$saleDiscount", totals.SaleDiscountKes);
        sale.Parameters.AddWithValue("$total", totals.TotalKes);
        sale.ExecuteNonQuery();
    }

    private static void InsertDocumentLine(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid documentId,
        ProductRecord product,
        int quantity,
        long discountKes,
        long lineTotalKes)
    {
        using var line = connection.CreateCommand();
        line.Transaction = transaction;
        line.CommandText = """
            INSERT INTO SalesDocumentLines (
                DocumentLineId, DocumentId, ProductId, ProductNameSnapshot,
                Quantity, UnitPriceKes, DiscountKes, LineTotalKes
            )
            VALUES (
                $lineId, $documentId, $productId, $productName,
                $quantity, $unitPrice, $discount, $lineTotal
            );
            """;
        line.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
        line.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
        line.Parameters.AddWithValue("$productId", product.ProductId.ToString("D"));
        line.Parameters.AddWithValue("$productName", product.Name);
        line.Parameters.AddWithValue("$quantity", quantity);
        line.Parameters.AddWithValue("$unitPrice", product.SellingPriceKes);
        line.Parameters.AddWithValue("$discount", discountKes);
        line.Parameters.AddWithValue("$lineTotal", lineTotalKes);
        line.ExecuteNonQuery();
    }

    private static void InsertSaleLine(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid saleId,
        ProductRecord product,
        int quantity,
        long discountKes,
        long lineTotalKes)
    {
        using var line = connection.CreateCommand();
        line.Transaction = transaction;
        line.CommandText = """
            INSERT INTO SaleLines (
                SaleLineId, SaleId, ProductId, ProductNameSnapshot, Quantity,
                UnitPriceKes, DiscountKes, LineTotalKes
            )
            VALUES (
                $lineId, $saleId, $productId, $productName, $quantity,
                $unitPrice, $discount, $lineTotal
            );
            """;
        line.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
        line.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
        line.Parameters.AddWithValue("$productId", product.ProductId.ToString("D"));
        line.Parameters.AddWithValue("$productName", product.Name);
        line.Parameters.AddWithValue("$quantity", quantity);
        line.Parameters.AddWithValue("$unitPrice", product.SellingPriceKes);
        line.Parameters.AddWithValue("$discount", discountKes);
        line.Parameters.AddWithValue("$lineTotal", lineTotalKes);
        line.ExecuteNonQuery();
    }

    private static void RecordInvoiceStockMovement(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid saleId,
        Guid userId,
        PreparedLine line,
        DateTimeOffset occurredUtc)
    {
        if (!line.Product.TracksStock)
        {
            return;
        }

        using (var updateStock = connection.CreateCommand())
        {
            updateStock.Transaction = transaction;
            updateStock.CommandText = """
                UPDATE Products
                SET StockQuantity = StockQuantity - $quantity
                WHERE ProductId = $productId AND TracksStock = 1
                    AND StockQuantity >= $quantity;
                """;
            updateStock.Parameters.AddWithValue("$quantity", line.Quantity);
            updateStock.Parameters.AddWithValue("$productId", line.Product.ProductId.ToString("D"));
            if (updateStock.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException($"There is not enough stock for {line.Product.Name}.");
            }
        }

        using var movement = connection.CreateCommand();
        movement.Transaction = transaction;
        movement.CommandText = """
            INSERT INTO StockMovements (
                StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                MovementType, UserId, SaleId
            )
            VALUES ($movementId, $productId, $occurredUtc, $quantity, 'sale', $userId, $saleId);
            """;
        movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
        movement.Parameters.AddWithValue("$productId", line.Product.ProductId.ToString("D"));
        movement.Parameters.AddWithValue("$occurredUtc", occurredUtc.ToString("O"));
        movement.Parameters.AddWithValue("$quantity", -line.Quantity);
        movement.Parameters.AddWithValue("$userId", userId.ToString("D"));
        movement.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
        movement.ExecuteNonQuery();
    }

    private static void InsertPayment(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid saleId,
        Guid userId,
        string method,
        long amountKes,
        string? reference,
        DateTimeOffset occurredUtc,
        string businessDate)
    {
        using var payment = connection.CreateCommand();
        payment.Transaction = transaction;
        payment.CommandText = """
            INSERT INTO Payments (
                PaymentId, SaleId, Method, Direction, AmountKes, ChangeKes,
                OccurredUtc, BusinessDate, UserId, Reference
            )
            VALUES (
                $paymentId, $saleId, $method, 'in', $amount, 0,
                $occurredUtc, $businessDate, $userId, $reference
            );
            """;
        payment.Parameters.AddWithValue("$paymentId", Guid.NewGuid().ToString("D"));
        payment.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
        payment.Parameters.AddWithValue("$method", method);
        payment.Parameters.AddWithValue("$amount", amountKes);
        payment.Parameters.AddWithValue("$occurredUtc", occurredUtc.ToString("O"));
        payment.Parameters.AddWithValue("$businessDate", businessDate);
        payment.Parameters.AddWithValue("$userId", userId.ToString("D"));
        payment.Parameters.AddWithValue("$reference", DbValue(reference));
        payment.ExecuteNonQuery();
    }

    private static SalesDocumentSnapshot? ReadDocument(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid documentId)
    {
        SalesDocumentSnapshot? snapshot;
        using (var document = connection.CreateCommand())
        {
            document.Transaction = transaction;
            document.CommandText = """
                SELECT d.DocumentId, d.SaleId, d.DocumentNumber, d.DocumentType,
                    d.Status, d.CreatedUtc, d.BusinessDate, u.DisplayName, d.CustomerName,
                    d.CustomerPhone, d.CustomerAddress, d.DueDate, d.Notes,
                    d.SubtotalKes, d.LineDiscountKes, d.SaleDiscountKes, d.TotalKes,
                    CASE WHEN d.SaleId IS NULL THEN 0
                        ELSE COALESCE(SUM(
                            CASE WHEN p.Direction = 'in'
                                THEN p.AmountKes - p.ChangeKes
                                ELSE -(p.AmountKes - p.ChangeKes)
                            END
                        ), 0)
                    END,
                    COALESCE((
                        SELECT SUM(n.AmountKes) FROM CustomerInvoiceNotes n
                        WHERE n.InvoiceDocumentId = d.DocumentId AND n.NoteType = 'credit'
                    ), 0),
                    COALESCE((
                        SELECT SUM(n.AmountKes) FROM CustomerInvoiceNotes n
                        WHERE n.InvoiceDocumentId = d.DocumentId AND n.NoteType = 'debit'
                    ), 0)
                FROM SalesDocuments d
                JOIN Users u ON u.UserId = d.CreatedByUserId
                LEFT JOIN Payments p ON p.SaleId = d.SaleId
                WHERE d.DocumentId = $documentId
                GROUP BY d.DocumentId;
                """;
            document.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
            using var reader = document.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var type = ParseType(reader.GetString(3));
            var status = reader.GetString(4);
            var total = reader.GetInt64(16);
            var paid = reader.GetInt64(17);
            var credits = reader.GetInt64(18);
            var debits = reader.GetInt64(19);
            snapshot = new SalesDocumentSnapshot(
                Guid.Parse(reader.GetString(0)),
                reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                type,
                status,
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11)
                    ? null
                    : DateOnly.ParseExact(reader.GetString(11), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetInt64(13),
                reader.GetInt64(14),
                reader.GetInt64(15),
                total,
                paid,
                credits,
                debits,
                type == SalesDocumentType.Invoice && status == "issued"
                    ? checked(total + debits - credits - paid)
                    : 0,
                [],
                []);
        }

        var lines = new List<SalesDocumentLineSnapshot>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT DocumentLineId, ProductId, ProductNameSnapshot,
                    Quantity, UnitPriceKes, DiscountKes, LineTotalKes
                FROM SalesDocumentLines
                WHERE DocumentId = $documentId
                ORDER BY rowid;
                """;
            command.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                lines.Add(new SalesDocumentLineSnapshot(
                    Guid.Parse(reader.GetString(0)),
                    Guid.Parse(reader.GetString(1)),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt64(4),
                    reader.GetInt64(5),
                    reader.GetInt64(6)));
            }
        }

        var payments = new List<SalesDocumentPaymentSnapshot>();
        if (snapshot.SaleId is Guid saleId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT p.OccurredUtc, COALESCE(u.DisplayName, 'Unknown user'),
                    p.Method, p.Direction, p.AmountKes, p.Reference
                FROM Payments p
                LEFT JOIN Users u ON u.UserId = p.UserId
                LEFT JOIN Sales correction ON correction.SaleId = p.SaleId
                WHERE p.SaleId = $saleId OR correction.OriginalSaleId = $saleId
                ORDER BY p.BusinessDate, p.OccurredUtc, p.PaymentId;
                """;
            command.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                payments.Add(new SalesDocumentPaymentSnapshot(
                    DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt64(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        return snapshot with { Lines = lines, Payments = payments };
    }

    private static ProductRecord? ReadProduct(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT ProductId, Name, SellingPriceKes, StockQuantity, TracksStock
            FROM Products
            WHERE ProductId = $productId AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new ProductRecord(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetInt64(2),
                reader.GetInt32(3),
                reader.GetInt32(4) == 1)
            : null;
    }

    private static void EnsureActiveUser(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A signed-in till user is required.", nameof(userId));
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM Users WHERE UserId = $userId AND IsActive = 1;";
        command.Parameters.AddWithValue("$userId", userId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new UnauthorizedAccessException("An active till user is required.");
        }
    }

    private static long GetManagerDiscountThreshold(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Value FROM AppSettings WHERE Key = 'discount_manager_threshold_kes';
            """;
        var value = command.ExecuteScalar() as string;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var threshold)
            || threshold < 0)
        {
            throw new InvalidDataException("The manager discount threshold setting is invalid.");
        }

        return threshold;
    }

    private static string CreateDocumentNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SalesDocumentType type,
        string businessDate)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO SalesDocumentSequences (DocumentType, BusinessYear, LastSequence)
            VALUES ($documentType, $year, 1)
            ON CONFLICT (DocumentType, BusinessYear)
            DO UPDATE SET LastSequence = LastSequence + 1
            RETURNING LastSequence;
            """;
        command.Parameters.AddWithValue("$documentType", ToDatabaseType(type));
        command.Parameters.AddWithValue("$year", businessDate[..4]);
        var sequence = Convert.ToInt32(
            command.ExecuteScalar(),
            CultureInfo.InvariantCulture);
        var prefix = type switch
        {
            SalesDocumentType.Quotation => "Q",
            SalesDocumentType.ProformaInvoice => "PI",
            SalesDocumentType.Invoice => "INV",
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        return $"{prefix}-{businessDate[..4]}-{sequence:000000}";
    }

    private static void ValidateRequest(CreateSalesDocumentRequest request)
    {
        if (request.UserId == Guid.Empty)
        {
            throw new ArgumentException("A signed-in till user is required.", nameof(request));
        }

        if (!Enum.IsDefined(request.Type))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Choose a valid document type.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.CustomerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CustomerPhone);
        if (request.CustomerName.Trim().Length > 120 || request.CustomerPhone.Trim().Length > 40)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Customer details are too long.");
        }

        if (request.CustomerAddress?.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Customer address cannot exceed 300 characters.");
        }

        if (request.Notes?.Trim().Length > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Document notes cannot exceed 500 characters.");
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new ArgumentException("A document must contain at least one product.", nameof(request));
        }

        if (request.Lines.Any(line => line.ProductId == Guid.Empty || line.Quantity <= 0))
        {
            throw new ArgumentException("Document items need a product and a positive quantity.", nameof(request));
        }

        if (request.Lines.Select(line => line.ProductId).Distinct().Count() != request.Lines.Count)
        {
            throw new ArgumentException("Each product can appear only once in the document.", nameof(request));
        }

        if (request.DueDate is DateOnly dueDate
            && request.Type != SalesDocumentType.Invoice)
        {
            throw new ArgumentException("Only a final invoice can have a due date.", nameof(request));
        }

        if (request.DueDate is DateOnly invoiceDueDate
            && invoiceDueDate < DateOnly.FromDateTime(DateTime.Today))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Invoice due date cannot be in the past.");
        }
    }

    private static bool IsPaymentMethod(string? method) =>
        method is "cash" or "M-Pesa" or "other";

    private static string ToDatabaseType(SalesDocumentType type) => type switch
    {
        SalesDocumentType.Quotation => "quotation",
        SalesDocumentType.ProformaInvoice => "proforma_invoice",
        SalesDocumentType.Invoice => "invoice",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static SalesDocumentType ParseType(string type) => type switch
    {
        "quotation" => SalesDocumentType.Quotation,
        "proforma_invoice" => SalesDocumentType.ProformaInvoice,
        "invoice" => SalesDocumentType.Invoice,
        _ => throw new InvalidDataException($"Unknown sales document type '{type}'.")
    };

    private static object DbValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private sealed record ProductRecord(
        Guid ProductId,
        string Name,
        long SellingPriceKes,
        int StockQuantity,
        bool TracksStock);

    private sealed record PreparedLine(
        ProductRecord Product,
        int Quantity,
        long DiscountKes);
}
