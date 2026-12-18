using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class SupplierPurchasingStore
{
    private readonly SqliteDatabase _database;

    public SupplierPurchasingStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<PurchaseOrderSnapshot> FindPurchaseOrders(
        string? query = null,
        string? status = null,
        int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Purchase order list size must be between 1 and 1000.");
        }

        if (status is not null
            && status is not ("draft" or "ordered" or "partially_received" or "received" or "cancelled"))
        {
            throw new ArgumentException("Choose a valid purchase order status.", nameof(status));
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT PurchaseOrderId
            FROM PurchaseOrders
            WHERE ($status IS NULL OR Status = $status)
                AND ($query IS NULL
                    OR instr(lower(OrderNumber), lower($query)) > 0
                    OR instr(lower(SupplierNameSnapshot), lower($query)) > 0)
            ORDER BY CreatedUtc DESC, OrderNumber DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$status", status is null ? DBNull.Value : status);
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

        return ids.Select(id => LoadPurchaseOrder(connection, id))
            .Where(order => order is not null)
            .Select(order => order!)
            .ToArray();
    }

    public PurchaseOrderSnapshot? GetPurchaseOrder(Guid purchaseOrderId)
    {
        using var connection = _database.OpenConnection();
        return LoadPurchaseOrder(connection, purchaseOrderId);
    }

    public PurchaseOrderSnapshot SaveDraft(SavePurchaseOrderDraftRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePurchaseOrderRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var supplier = GetSupplier(connection, transaction, request.SupplierId);
        var now = DateTimeOffset.UtcNow;
        var purchaseOrderId = request.PurchaseOrderId ?? Guid.NewGuid();

        if (request.PurchaseOrderId is Guid existingId)
        {
            EnsureDraftPurchaseOrder(connection, transaction, existingId);
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE PurchaseOrders
                SET SupplierId = $supplierId,
                    SupplierNameSnapshot = $supplierName,
                    SupplierContactSnapshot = $contactName,
                    SupplierPhoneSnapshot = $phone,
                    SupplierEmailSnapshot = $email,
                    SupplierAddressSnapshot = $address,
                    ExpectedDeliveryDate = $expectedDate,
                    Notes = $notes
                WHERE PurchaseOrderId = $purchaseOrderId AND Status = 'draft';
                """;
            AddPurchaseOrderHeaderParameters(update, request, purchaseOrderId, supplier);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The draft purchase order could not be updated.");
            }

            using var deleteLines = connection.CreateCommand();
            deleteLines.Transaction = transaction;
            deleteLines.CommandText = "DELETE FROM PurchaseOrderLines WHERE PurchaseOrderId = $purchaseOrderId;";
            deleteLines.Parameters.AddWithValue("$purchaseOrderId", existingId.ToString("D"));
            deleteLines.ExecuteNonQuery();
        }
        else
        {
            var orderNumber = NextDocumentNumber(
                connection,
                transaction,
                "purchase_order",
                "PO");
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO PurchaseOrders (
                    PurchaseOrderId, OrderNumber, SupplierId, SupplierNameSnapshot,
                    SupplierContactSnapshot, SupplierPhoneSnapshot, SupplierEmailSnapshot,
                    SupplierAddressSnapshot, CreatedUtc, ExpectedDeliveryDate, Status,
                    Notes, CreatedByUserId
                )
                VALUES (
                    $purchaseOrderId, $orderNumber, $supplierId, $supplierName,
                    $contactName, $phone, $email, $address, $createdUtc, $expectedDate,
                    'draft', $notes, $managerUserId
                );
                """;
            AddPurchaseOrderHeaderParameters(insert, request, purchaseOrderId, supplier);
            insert.Parameters.AddWithValue("$orderNumber", orderNumber);
            insert.Parameters.AddWithValue("$createdUtc", now.ToString("O", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$managerUserId", request.ManagerUserId.ToString("D"));
            insert.ExecuteNonQuery();
        }

        foreach (var requestedLine in request.Lines)
        {
            var product = GetTrackedProduct(connection, transaction, requestedLine.ProductId);
            using var line = connection.CreateCommand();
            line.Transaction = transaction;
            line.CommandText = """
                INSERT INTO PurchaseOrderLines (
                    PurchaseOrderLineId, PurchaseOrderId, ProductId, ProductNameSnapshot,
                    OrderedQuantity, ReceivedQuantity, UnitCostKes
                )
                VALUES (
                    $lineId, $purchaseOrderId, $productId, $productName,
                    $quantity, 0, $unitCost
                );
                """;
            line.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
            line.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
            line.Parameters.AddWithValue("$productId", requestedLine.ProductId.ToString("D"));
            line.Parameters.AddWithValue("$productName", product.Name);
            line.Parameters.AddWithValue("$quantity", requestedLine.Quantity);
            line.Parameters.AddWithValue("$unitCost", requestedLine.UnitCostKes);
            line.ExecuteNonQuery();
        }

        transaction.Commit();
        return LoadPurchaseOrder(connection, purchaseOrderId)
            ?? throw new InvalidDataException("The saved purchase order could not be reloaded.");
    }

    public PurchaseOrderSnapshot MarkPurchaseOrderOrdered(Guid managerUserId, Guid purchaseOrderId)
    {
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE PurchaseOrders
            SET Status = 'ordered', OrderedUtc = $orderedUtc
            WHERE PurchaseOrderId = $purchaseOrderId AND Status = 'draft';
            """;
        update.Parameters.AddWithValue("$orderedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        update.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        if (update.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("Only a draft purchase order can be marked as ordered.");
        }

        transaction.Commit();
        return LoadPurchaseOrder(connection, purchaseOrderId)
            ?? throw new InvalidDataException("The purchase order could not be reloaded.");
    }

    public PurchaseOrderSnapshot CancelPurchaseOrder(Guid managerUserId, Guid purchaseOrderId)
    {
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE PurchaseOrders
            SET Status = 'cancelled', CancelledUtc = $cancelledUtc
            WHERE PurchaseOrderId = $purchaseOrderId
                AND Status IN ('draft', 'ordered', 'partially_received');
            """;
        update.Parameters.AddWithValue("$cancelledUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        update.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        if (update.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("This purchase order can no longer be cancelled.");
        }

        transaction.Commit();
        return LoadPurchaseOrder(connection, purchaseOrderId)
            ?? throw new InvalidDataException("The purchase order could not be reloaded.");
    }

    public PurchaseOrderReceiptResult ReceivePurchaseOrder(ReceivePurchaseOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateReceiptRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var order = ReadOrderForReceiving(connection, transaction, request.PurchaseOrderId);
        if (order.Status is not ("ordered" or "partially_received"))
        {
            throw new InvalidOperationException("Only an ordered purchase order with outstanding items can be received.");
        }

        var occurredUtc = DateTimeOffset.UtcNow;
        var receiptId = Guid.NewGuid();
        var receiptNumber = NextDocumentNumber(
            connection,
            transaction,
            "purchase_order_receipt",
            "PR");
        var supplierReference = NormalizeOptional(request.SupplierReference);
        using (var receipt = connection.CreateCommand())
        {
            receipt.Transaction = transaction;
            receipt.CommandText = """
                INSERT INTO PurchaseOrderReceipts (
                    PurchaseOrderReceiptId, ReceiptNumber, PurchaseOrderId,
                    SupplierReference, ReceivedUtc, ReceivedByUserId
                )
                VALUES (
                    $receiptId, $receiptNumber, $purchaseOrderId,
                    $supplierReference, $receivedUtc, $userId
                );
                """;
            receipt.Parameters.AddWithValue("$receiptId", receiptId.ToString("D"));
            receipt.Parameters.AddWithValue("$receiptNumber", receiptNumber);
            receipt.Parameters.AddWithValue("$purchaseOrderId", request.PurchaseOrderId.ToString("D"));
            receipt.Parameters.AddWithValue(
                "$supplierReference",
                supplierReference is null ? DBNull.Value : supplierReference);
            receipt.Parameters.AddWithValue("$receivedUtc", occurredUtc.ToString("O", CultureInfo.InvariantCulture));
            receipt.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            receipt.ExecuteNonQuery();
        }

        var receivedLines = new List<WarehouseReceiptResult>();
        foreach (var requestedLine in request.Lines)
        {
            var line = ReadOrderLine(
                connection,
                transaction,
                request.PurchaseOrderId,
                requestedLine.PurchaseOrderLineId);
            if (requestedLine.Quantity > line.OutstandingQuantity)
            {
                throw new InvalidOperationException(
                    $"Only {line.OutstandingQuantity} unit(s) of {line.ProductName} remain on this order.");
            }

            var previousQuantity = GetWarehouseQuantity(connection, transaction, line.ProductId);
            var newQuantity = checked(previousQuantity + requestedLine.Quantity);
            UpdateWarehouseQuantity(
                connection,
                transaction,
                line.ProductId,
                previousQuantity,
                newQuantity);
            UpdateProductPurchasePrice(connection, transaction, line.ProductId, line.UnitCostKes);

            using (var updateLine = connection.CreateCommand())
            {
                updateLine.Transaction = transaction;
                updateLine.CommandText = """
                    UPDATE PurchaseOrderLines
                    SET ReceivedQuantity = ReceivedQuantity + $quantity
                    WHERE PurchaseOrderLineId = $lineId
                        AND PurchaseOrderId = $purchaseOrderId
                        AND ReceivedQuantity + $quantity <= OrderedQuantity;
                    """;
                updateLine.Parameters.AddWithValue("$quantity", requestedLine.Quantity);
                updateLine.Parameters.AddWithValue("$lineId", requestedLine.PurchaseOrderLineId.ToString("D"));
                updateLine.Parameters.AddWithValue("$purchaseOrderId", request.PurchaseOrderId.ToString("D"));
                if (updateLine.ExecuteNonQuery() != 1)
                {
                    throw new InvalidOperationException("The purchase order line changed. Refresh and try again.");
                }
            }

            using (var movement = connection.CreateCommand())
            {
                movement.Transaction = transaction;
                movement.CommandText = """
                    INSERT INTO WarehouseMovements (
                        WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
                        MovementType, Reason, UserId, SupplierId, SupplierReference,
                        UnitCostKes, PurchaseOrderReceiptId
                    )
                    VALUES (
                        $movementId, $productId, $occurredUtc, $quantity,
                        'supplier_receipt', $reason, $userId, $supplierId, $supplierReference,
                        $unitCost, $receiptId
                    );
                    """;
                movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                movement.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
                movement.Parameters.AddWithValue("$occurredUtc", occurredUtc.ToString("O", CultureInfo.InvariantCulture));
                movement.Parameters.AddWithValue("$quantity", requestedLine.Quantity);
                movement.Parameters.AddWithValue("$reason", $"Received against {order.OrderNumber}");
                movement.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
                movement.Parameters.AddWithValue("$supplierId", order.SupplierId.ToString("D"));
                movement.Parameters.AddWithValue(
                    "$supplierReference",
                    supplierReference is null ? DBNull.Value : supplierReference);
                movement.Parameters.AddWithValue("$unitCost", line.UnitCostKes);
                movement.Parameters.AddWithValue("$receiptId", receiptId.ToString("D"));
                movement.ExecuteNonQuery();
            }

            receivedLines.Add(new WarehouseReceiptResult(
                line.ProductId,
                line.ProductName,
                order.SupplierName,
                previousQuantity,
                newQuantity,
                line.UnitCostKes,
                supplierReference));
        }

        var status = HasOutstandingLines(connection, transaction, request.PurchaseOrderId)
            ? "partially_received"
            : "received";
        using (var updateOrder = connection.CreateCommand())
        {
            updateOrder.Transaction = transaction;
            updateOrder.CommandText = """
                UPDATE PurchaseOrders
                SET Status = $status
                WHERE PurchaseOrderId = $purchaseOrderId
                    AND Status IN ('ordered', 'partially_received');
                """;
            updateOrder.Parameters.AddWithValue("$status", status);
            updateOrder.Parameters.AddWithValue("$purchaseOrderId", request.PurchaseOrderId.ToString("D"));
            if (updateOrder.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The purchase order status changed. Refresh and try again.");
            }
        }

        transaction.Commit();
        return new PurchaseOrderReceiptResult(
            request.PurchaseOrderId,
            order.OrderNumber,
            receiptNumber,
            status,
            receivedLines);
    }

    public IReadOnlyList<SupplierReturnSnapshot> FindSupplierReturns(
        string? query = null,
        string? status = null,
        int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Supplier return list size must be between 1 and 1000.");
        }

        if (status is not null && status is not ("draft" or "posted" or "cancelled"))
        {
            throw new ArgumentException("Choose a valid supplier return status.", nameof(status));
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT SupplierReturnId
            FROM SupplierReturns
            WHERE ($status IS NULL OR Status = $status)
                AND ($query IS NULL
                    OR instr(lower(ReturnNumber), lower($query)) > 0
                    OR instr(lower(SupplierNameSnapshot), lower($query)) > 0
                    OR instr(lower(Reason), lower($query)) > 0)
            ORDER BY CreatedUtc DESC, ReturnNumber DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$status", status is null ? DBNull.Value : status);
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

        return ids.Select(id => LoadSupplierReturn(connection, id))
            .Where(note => note is not null)
            .Select(note => note!)
            .ToArray();
    }

    public SupplierReturnSnapshot? GetSupplierReturn(Guid supplierReturnId)
    {
        using var connection = _database.OpenConnection();
        return LoadSupplierReturn(connection, supplierReturnId);
    }

    public SupplierReturnSnapshot CreateSupplierReturn(CreateSupplierReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSupplierReturnRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var supplier = GetSupplier(connection, transaction, request.SupplierId);
        var now = DateTimeOffset.UtcNow;
        var returnId = Guid.NewGuid();
        var returnNumber = NextDocumentNumber(
            connection,
            transaction,
            "supplier_return",
            "SRN");

        using (var header = connection.CreateCommand())
        {
            header.Transaction = transaction;
            header.CommandText = """
                INSERT INTO SupplierReturns (
                    SupplierReturnId, ReturnNumber, SupplierId, SupplierNameSnapshot,
                    SupplierPhoneSnapshot, SupplierAddressSnapshot, CreatedUtc, Status,
                    Reason, SupplierReference, Notes, CreatedByUserId
                )
                VALUES (
                    $returnId, $returnNumber, $supplierId, $supplierName,
                    $phone, $address, $createdUtc, 'draft',
                    $reason, $supplierReference, $notes, $userId
                );
                """;
            header.Parameters.AddWithValue("$returnId", returnId.ToString("D"));
            header.Parameters.AddWithValue("$returnNumber", returnNumber);
            header.Parameters.AddWithValue("$supplierId", request.SupplierId.ToString("D"));
            header.Parameters.AddWithValue("$supplierName", supplier.Name);
            header.Parameters.AddWithValue("$phone", ToDatabaseValue(supplier.Phone));
            header.Parameters.AddWithValue("$address", ToDatabaseValue(supplier.Address));
            header.Parameters.AddWithValue("$createdUtc", now.ToString("O", CultureInfo.InvariantCulture));
            header.Parameters.AddWithValue("$reason", request.Reason.Trim());
            header.Parameters.AddWithValue(
                "$supplierReference",
                ToDatabaseValue(request.SupplierReference));
            header.Parameters.AddWithValue("$notes", ToDatabaseValue(request.Notes));
            header.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            header.ExecuteNonQuery();
        }

        var lineValues = new List<long>(request.Lines.Count);
        foreach (var requestedLine in request.Lines)
        {
            var product = GetTrackedProduct(connection, transaction, requestedLine.ProductId);
            lineValues.Add(checked((long)requestedLine.Quantity * product.UnitCostKes));
            using var line = connection.CreateCommand();
            line.Transaction = transaction;
            line.CommandText = """
                INSERT INTO SupplierReturnLines (
                    SupplierReturnLineId, SupplierReturnId, ProductId,
                    ProductNameSnapshot, Quantity, UnitCostKes
                )
                VALUES (
                    $lineId, $returnId, $productId, $productName, $quantity, $unitCost
                );
                """;
            line.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
            line.Parameters.AddWithValue("$returnId", returnId.ToString("D"));
            line.Parameters.AddWithValue("$productId", requestedLine.ProductId.ToString("D"));
            line.Parameters.AddWithValue("$productName", product.Name);
            line.Parameters.AddWithValue("$quantity", requestedLine.Quantity);
            line.Parameters.AddWithValue("$unitCost", product.UnitCostKes);
            line.ExecuteNonQuery();
        }

        _ = lineValues.Aggregate(0L, (total, value) => checked(total + value));
        transaction.Commit();
        return LoadSupplierReturn(connection, returnId)
            ?? throw new InvalidDataException("The saved supplier return note could not be reloaded.");
    }

    public SupplierReturnSnapshot PostSupplierReturn(Guid managerUserId, Guid supplierReturnId)
    {
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        var note = ReadSupplierReturnForPosting(connection, transaction, supplierReturnId);
        if (note.Status != "draft")
        {
            throw new InvalidOperationException("Only a draft supplier return note can be posted.");
        }

        var lines = ReadSupplierReturnLines(connection, supplierReturnId, transaction);
        if (lines.Count == 0)
        {
            throw new InvalidOperationException("The supplier return note has no items.");
        }

        var postedUtc = DateTimeOffset.UtcNow;
        foreach (var line in lines)
        {
            var warehouseQuantity = GetWarehouseQuantity(connection, transaction, line.ProductId);
            if (warehouseQuantity < line.Quantity)
            {
                throw new InvalidOperationException(
                    $"Only {warehouseQuantity} unit(s) of {line.ProductName} are in the warehouse; "
                    + $"{line.Quantity} cannot be returned.");
            }

            UpdateWarehouseQuantity(
                connection,
                transaction,
                line.ProductId,
                warehouseQuantity,
                warehouseQuantity - line.Quantity);

            using var movement = connection.CreateCommand();
            movement.Transaction = transaction;
            movement.CommandText = """
                INSERT INTO WarehouseMovements (
                    WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
                    MovementType, Reason, UserId, SupplierId, SupplierReference,
                    UnitCostKes, SupplierReturnId
                )
                VALUES (
                    $movementId, $productId, $occurredUtc, $quantity,
                    'supplier_return', $reason, $userId, $supplierId, $supplierReference,
                    $unitCost, $returnId
                );
                """;
            movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
            movement.Parameters.AddWithValue("$productId", line.ProductId.ToString("D"));
            movement.Parameters.AddWithValue("$occurredUtc", postedUtc.ToString("O", CultureInfo.InvariantCulture));
            movement.Parameters.AddWithValue("$quantity", -line.Quantity);
            movement.Parameters.AddWithValue("$reason", note.Reason);
            movement.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            movement.Parameters.AddWithValue("$supplierId", note.SupplierId.ToString("D"));
            movement.Parameters.AddWithValue(
                "$supplierReference",
                note.SupplierReference is null ? DBNull.Value : note.SupplierReference);
            movement.Parameters.AddWithValue("$unitCost", line.UnitCostKes);
            movement.Parameters.AddWithValue("$returnId", supplierReturnId.ToString("D"));
            movement.ExecuteNonQuery();
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE SupplierReturns
                SET Status = 'posted', PostedUtc = $postedUtc, PostedByUserId = $userId
                WHERE SupplierReturnId = $returnId AND Status = 'draft';
                """;
            update.Parameters.AddWithValue("$postedUtc", postedUtc.ToString("O", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            update.Parameters.AddWithValue("$returnId", supplierReturnId.ToString("D"));
            if (update.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The supplier return note status changed. Refresh and try again.");
            }
        }

        transaction.Commit();
        return LoadSupplierReturn(connection, supplierReturnId)
            ?? throw new InvalidDataException("The posted supplier return note could not be reloaded.");
    }

    public SupplierReturnSnapshot CancelSupplierReturn(Guid managerUserId, Guid supplierReturnId)
    {
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE SupplierReturns
            SET Status = 'cancelled', CancelledUtc = $cancelledUtc
            WHERE SupplierReturnId = $returnId AND Status = 'draft';
            """;
        update.Parameters.AddWithValue(
            "$cancelledUtc",
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        update.Parameters.AddWithValue("$returnId", supplierReturnId.ToString("D"));
        if (update.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("Only a draft supplier return note can be cancelled.");
        }

        transaction.Commit();
        return LoadSupplierReturn(connection, supplierReturnId)
            ?? throw new InvalidDataException("The supplier return note could not be reloaded.");
    }

    private static void ValidatePurchaseOrderRequest(SavePurchaseOrderDraftRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.SupplierId == Guid.Empty)
        {
            throw new ArgumentException("Choose a manager and supplier for the purchase order.", nameof(request));
        }

        if (request.Lines.Count == 0)
        {
            throw new ArgumentException("Add at least one product to the purchase order.", nameof(request));
        }

        if (request.Lines.Select(line => line.ProductId).Distinct().Count() != request.Lines.Count)
        {
            throw new ArgumentException("A product can appear only once on a purchase order.", nameof(request));
        }

        if (request.Lines.Any(line =>
                line.ProductId == Guid.Empty || line.Quantity <= 0 || line.UnitCostKes < 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Each order line needs a product, positive quantity and non-negative unit cost.");
        }

        _ = request.Lines.Aggregate(
            0L,
            (total, line) => checked(total + checked((long)line.Quantity * line.UnitCostKes)));
        ValidateOptionalLength(request.Notes, 2000, "Purchase order notes");
    }

    private static void ValidateReceiptRequest(ReceivePurchaseOrderRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.PurchaseOrderId == Guid.Empty)
        {
            throw new ArgumentException("A manager and purchase order are required to receive stock.", nameof(request));
        }

        if (request.Lines.Count == 0
            || request.Lines.Select(line => line.PurchaseOrderLineId).Distinct().Count() != request.Lines.Count
            || request.Lines.Any(line => line.PurchaseOrderLineId == Guid.Empty || line.Quantity <= 0))
        {
            throw new ArgumentException("Enter a positive received quantity for at least one order line.", nameof(request));
        }

        ValidateOptionalLength(request.SupplierReference, 100, "Supplier references");
    }

    private static void ValidateSupplierReturnRequest(CreateSupplierReturnRequest request)
    {
        if (request.ManagerUserId == Guid.Empty || request.SupplierId == Guid.Empty)
        {
            throw new ArgumentException("Choose a manager and supplier for the return note.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
        ValidateLength(request.Reason, 500, "Return reasons");
        ValidateOptionalLength(request.SupplierReference, 100, "Supplier references");
        ValidateOptionalLength(request.Notes, 2000, "Return note details");
        if (request.Lines.Count == 0
            || request.Lines.Select(line => line.ProductId).Distinct().Count() != request.Lines.Count
            || request.Lines.Any(line => line.ProductId == Guid.Empty || line.Quantity <= 0))
        {
            throw new ArgumentException(
                "Add at least one product with a positive return quantity; products may appear only once.",
                nameof(request));
        }
    }

    private static PurchaseOrderSnapshot? LoadPurchaseOrder(SqliteConnection connection, Guid purchaseOrderId)
    {
        PurchaseOrderHeader? header;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT o.PurchaseOrderId, o.OrderNumber, o.SupplierId, o.SupplierNameSnapshot,
                    o.SupplierContactSnapshot, o.SupplierPhoneSnapshot, o.SupplierEmailSnapshot,
                    o.SupplierAddressSnapshot, o.CreatedUtc, o.ExpectedDeliveryDate, o.Status,
                    o.Notes, u.DisplayName
                FROM PurchaseOrders o
                JOIN Users u ON u.UserId = o.CreatedByUserId
                WHERE o.PurchaseOrderId = $purchaseOrderId;
                """;
            command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
            using var reader = command.ExecuteReader();
            header = reader.Read() ? ReadPurchaseOrderHeader(reader) : null;
        }

        if (header is null)
        {
            return null;
        }

        var lines = new List<PurchaseOrderLineSnapshot>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT PurchaseOrderLineId, ProductId, ProductNameSnapshot,
                    OrderedQuantity, ReceivedQuantity, UnitCostKes
                FROM PurchaseOrderLines
                WHERE PurchaseOrderId = $purchaseOrderId
                ORDER BY ProductNameSnapshot COLLATE NOCASE;
                """;
            command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                lines.Add(new PurchaseOrderLineSnapshot(
                    Guid.Parse(reader.GetString(0)),
                    Guid.Parse(reader.GetString(1)),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetInt64(5)));
            }
        }

        return new PurchaseOrderSnapshot(
            header.PurchaseOrderId,
            header.OrderNumber,
            header.SupplierId,
            header.SupplierName,
            header.ContactName,
            header.Phone,
            header.Email,
            header.Address,
            header.CreatedUtc,
            header.ExpectedDeliveryDate,
            header.Status,
            header.Notes,
            header.CreatedByName,
            lines);
    }

    private static SupplierReturnSnapshot? LoadSupplierReturn(SqliteConnection connection, Guid supplierReturnId)
    {
        SupplierReturnHeader? header;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT r.SupplierReturnId, r.ReturnNumber, r.SupplierId, r.SupplierNameSnapshot,
                    r.SupplierPhoneSnapshot, r.SupplierAddressSnapshot, r.CreatedUtc,
                    r.Status, r.Reason, r.SupplierReference, r.Notes, created.DisplayName,
                    posted.DisplayName, r.PostedUtc
                FROM SupplierReturns r
                JOIN Users created ON created.UserId = r.CreatedByUserId
                LEFT JOIN Users posted ON posted.UserId = r.PostedByUserId
                WHERE r.SupplierReturnId = $returnId;
                """;
            command.Parameters.AddWithValue("$returnId", supplierReturnId.ToString("D"));
            using var reader = command.ExecuteReader();
            header = reader.Read() ? ReadSupplierReturnHeader(reader) : null;
        }

        if (header is null)
        {
            return null;
        }

        var lines = ReadSupplierReturnLines(connection, supplierReturnId);
        return new SupplierReturnSnapshot(
            header.SupplierReturnId,
            header.ReturnNumber,
            header.SupplierId,
            header.SupplierName,
            header.Phone,
            header.Address,
            header.CreatedUtc,
            header.Status,
            header.Reason,
            header.SupplierReference,
            header.Notes,
            header.CreatedByName,
            header.PostedByName,
            header.PostedUtc,
            lines);
    }

    private static PurchaseOrderHeader ReadPurchaseOrderHeader(SqliteDataReader reader)
    {
        var expectedDate = ReadNullableString(reader, 9);
        return new PurchaseOrderHeader(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            Guid.Parse(reader.GetString(2)),
            reader.GetString(3),
            ReadNullableString(reader, 4),
            ReadNullableString(reader, 5),
            ReadNullableString(reader, 6),
            ReadNullableString(reader, 7),
            DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
            expectedDate is null
                ? null
                : DateOnly.ParseExact(expectedDate, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            reader.GetString(10),
            ReadNullableString(reader, 11),
            reader.GetString(12));
    }

    private static SupplierReturnHeader ReadSupplierReturnHeader(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            Guid.Parse(reader.GetString(2)),
            reader.GetString(3),
            ReadNullableString(reader, 4),
            ReadNullableString(reader, 5),
            DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
            reader.GetString(7),
            reader.GetString(8),
            ReadNullableString(reader, 9),
            ReadNullableString(reader, 10),
            reader.GetString(11),
            ReadNullableString(reader, 12),
            reader.IsDBNull(13)
                ? null
                : DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture));

    private static List<SupplierReturnLineSnapshot> ReadSupplierReturnLines(
        SqliteConnection connection,
        Guid supplierReturnId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT SupplierReturnLineId, ProductId, ProductNameSnapshot, Quantity, UnitCostKes
            FROM SupplierReturnLines
            WHERE SupplierReturnId = $returnId
            ORDER BY ProductNameSnapshot COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$returnId", supplierReturnId.ToString("D"));
        var lines = new List<SupplierReturnLineSnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(new SupplierReturnLineSnapshot(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt64(4)));
        }

        return lines;
    }

    private static OrderHeader ReadOrderForReceiving(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid purchaseOrderId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT SupplierId, SupplierNameSnapshot, OrderNumber, Status
            FROM PurchaseOrders
            WHERE PurchaseOrderId = $purchaseOrderId;
            """;
        command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("The purchase order was not found.");
        }

        return new OrderHeader(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3));
    }

    private static OrderLine ReadOrderLine(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid purchaseOrderId,
        Guid purchaseOrderLineId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT ProductId, ProductNameSnapshot, OrderedQuantity, ReceivedQuantity, UnitCostKes
            FROM PurchaseOrderLines
            WHERE PurchaseOrderId = $purchaseOrderId
                AND PurchaseOrderLineId = $lineId;
            """;
        command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        command.Parameters.AddWithValue("$lineId", purchaseOrderLineId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("An item on this purchase order could not be found.");
        }

        var orderedQuantity = reader.GetInt32(2);
        var receivedQuantity = reader.GetInt32(3);
        return new OrderLine(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            orderedQuantity - receivedQuantity,
            reader.GetInt64(4));
    }

    private static bool HasOutstandingLines(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid purchaseOrderId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM PurchaseOrderLines
            WHERE PurchaseOrderId = $purchaseOrderId AND ReceivedQuantity < OrderedQuantity
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        return command.ExecuteScalar() is not null;
    }

    private static int GetWarehouseQuantity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using (var ensure = connection.CreateCommand())
        {
            ensure.Transaction = transaction;
            ensure.CommandText = """
                INSERT INTO WarehouseStock (ProductId, StockQuantity)
                VALUES ($productId, 0)
                ON CONFLICT(ProductId) DO NOTHING;
                """;
            ensure.Parameters.AddWithValue("$productId", productId.ToString("D"));
            ensure.ExecuteNonQuery();
        }

        using var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = "SELECT StockQuantity FROM WarehouseStock WHERE ProductId = $productId;";
        query.Parameters.AddWithValue("$productId", productId.ToString("D"));
        return Convert.ToInt32(query.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void UpdateWarehouseQuantity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId,
        int previousQuantity,
        int newQuantity)
    {
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE WarehouseStock
            SET StockQuantity = $newQuantity
            WHERE ProductId = $productId AND StockQuantity = $previousQuantity;
            """;
        update.Parameters.AddWithValue("$newQuantity", newQuantity);
        update.Parameters.AddWithValue("$productId", productId.ToString("D"));
        update.Parameters.AddWithValue("$previousQuantity", previousQuantity);
        if (update.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("The warehouse quantity changed. Refresh and try again.");
        }
    }

    private static void UpdateProductPurchasePrice(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId,
        long unitCostKes)
    {
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE Products
            SET PurchasePriceKes = $unitCost
            WHERE ProductId = $productId AND IsActive = 1 AND TracksStock = 1;
            """;
        update.Parameters.AddWithValue("$unitCost", unitCostKes);
        update.Parameters.AddWithValue("$productId", productId.ToString("D"));
        if (update.ExecuteNonQuery() != 1)
        {
            throw new KeyNotFoundException("A tracked product on this document is no longer available.");
        }
    }

    private static ProductSnapshot GetTrackedProduct(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Name, PurchasePriceKes
            FROM Products
            WHERE ProductId = $productId AND IsActive = 1 AND TracksStock = 1;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("Choose an active product that tracks stock.");
        }

        return new ProductSnapshot(reader.GetString(0), reader.GetInt64(1));
    }

    private static SupplierSnapshot GetSupplier(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Name, ContactName, Phone, Email, Address
            FROM Suppliers
            WHERE SupplierId = $supplierId;
            """;
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("Choose a supplier from the supplier list.");
        }

        return new SupplierSnapshot(
            reader.GetString(0),
            ReadNullableString(reader, 1),
            ReadNullableString(reader, 2),
            ReadNullableString(reader, 3),
            ReadNullableString(reader, 4));
    }

    private static void EnsureDraftPurchaseOrder(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid purchaseOrderId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Status FROM PurchaseOrders WHERE PurchaseOrderId = $purchaseOrderId;";
        command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        var status = command.ExecuteScalar() as string;
        if (status is null)
        {
            throw new KeyNotFoundException("The purchase order was not found.");
        }

        if (status != "draft")
        {
            throw new InvalidOperationException("Only a draft purchase order can be edited.");
        }
    }

    private static SupplierReturnHeader ReadSupplierReturnForPosting(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid supplierReturnId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT SupplierId, SupplierNameSnapshot, Status, Reason, SupplierReference
            FROM SupplierReturns
            WHERE SupplierReturnId = $returnId;
            """;
        command.Parameters.AddWithValue("$returnId", supplierReturnId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("The supplier return note was not found.");
        }

        return new SupplierReturnHeader(
            supplierReturnId,
            string.Empty,
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            null,
            null,
            DateTimeOffset.MinValue,
            reader.GetString(2),
            reader.GetString(3),
            ReadNullableString(reader, 4),
            null,
            string.Empty,
            null,
            null);
    }

    private static void AddPurchaseOrderHeaderParameters(
        SqliteCommand command,
        SavePurchaseOrderDraftRequest request,
        Guid purchaseOrderId,
        SupplierSnapshot supplier)
    {
        command.Parameters.AddWithValue("$purchaseOrderId", purchaseOrderId.ToString("D"));
        command.Parameters.AddWithValue("$supplierId", request.SupplierId.ToString("D"));
        command.Parameters.AddWithValue("$supplierName", supplier.Name);
        command.Parameters.AddWithValue("$contactName", ToDatabaseValue(supplier.ContactName));
        command.Parameters.AddWithValue("$phone", ToDatabaseValue(supplier.Phone));
        command.Parameters.AddWithValue("$email", ToDatabaseValue(supplier.Email));
        command.Parameters.AddWithValue("$address", ToDatabaseValue(supplier.Address));
        command.Parameters.AddWithValue(
            "$expectedDate",
            request.ExpectedDeliveryDate is DateOnly date
                ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : DBNull.Value);
        command.Parameters.AddWithValue("$notes", ToDatabaseValue(request.Notes));
    }

    private static string NextDocumentNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string documentType,
        string prefix)
    {
        var date = DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        using (var increment = connection.CreateCommand())
        {
            increment.Transaction = transaction;
            increment.CommandText = """
                INSERT INTO SupplierDocumentSequences (SequenceDate, DocumentType, LastNumber)
                VALUES ($date, $documentType, 1)
                ON CONFLICT(SequenceDate, DocumentType)
                DO UPDATE SET LastNumber = LastNumber + 1;
                """;
            increment.Parameters.AddWithValue("$date", date);
            increment.Parameters.AddWithValue("$documentType", documentType);
            increment.ExecuteNonQuery();
        }

        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = """
            SELECT LastNumber FROM SupplierDocumentSequences
            WHERE SequenceDate = $date AND DocumentType = $documentType;
            """;
        read.Parameters.AddWithValue("$date", date);
        read.Parameters.AddWithValue("$documentType", documentType);
        var number = Convert.ToInt32(read.ExecuteScalar(), CultureInfo.InvariantCulture);
        return $"{prefix}-{date}-{number:D4}";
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
            throw new UnauthorizedAccessException("An active manager is required for supplier documents.");
        }
    }

    private static void ValidateOptionalLength(string? value, int maximum, string label)
    {
        if (value is not null && value.Trim().Length > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"{label} cannot exceed {maximum} characters.");
        }
    }

    private static void ValidateLength(string value, int maximum, string label)
    {
        if (value.Trim().Length > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"{label} cannot exceed {maximum} characters.");
        }
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object ToDatabaseValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private sealed record SupplierSnapshot(
        string Name,
        string? ContactName,
        string? Phone,
        string? Email,
        string? Address);

    private sealed record ProductSnapshot(string Name, long UnitCostKes);

    private sealed record PurchaseOrderHeader(
        Guid PurchaseOrderId,
        string OrderNumber,
        Guid SupplierId,
        string SupplierName,
        string? ContactName,
        string? Phone,
        string? Email,
        string? Address,
        DateTimeOffset CreatedUtc,
        DateOnly? ExpectedDeliveryDate,
        string Status,
        string? Notes,
        string CreatedByName);

    private sealed record OrderHeader(Guid SupplierId, string SupplierName, string OrderNumber, string Status);

    private sealed record OrderLine(Guid ProductId, string ProductName, int OutstandingQuantity, long UnitCostKes);

    private sealed record SupplierReturnHeader(
        Guid SupplierReturnId,
        string ReturnNumber,
        Guid SupplierId,
        string SupplierName,
        string? Phone,
        string? Address,
        DateTimeOffset CreatedUtc,
        string Status,
        string Reason,
        string? SupplierReference,
        string? Notes,
        string CreatedByName,
        string? PostedByName,
        DateTimeOffset? PostedUtc);
}
