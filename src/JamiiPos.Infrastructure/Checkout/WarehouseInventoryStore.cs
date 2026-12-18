using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class WarehouseInventoryStore
{
    private readonly SqliteDatabase _database;

    public WarehouseInventoryStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<WarehouseProduct> FindProducts(string? query = null, int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Product list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.ProductId, p.Name, p.Category, p.Barcode, p.PurchasePriceKes,
                p.SellingPriceKes, COALESCE(w.StockQuantity, 0), p.StockQuantity,
                p.ReorderLevel, s.Name
            FROM Products p
            LEFT JOIN WarehouseStock w ON w.ProductId = p.ProductId
            LEFT JOIN Suppliers s ON s.SupplierId = p.SupplierId
            WHERE p.IsActive = 1 AND p.TracksStock = 1
                AND ($query IS NULL
                    OR instr(lower(p.Name), lower($query)) > 0
                    OR p.Barcode = $query
                    OR instr(lower(COALESCE(s.Name, '')), lower($query)) > 0)
            ORDER BY p.Name COLLATE NOCASE
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$query",
            string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim());
        command.Parameters.AddWithValue("$limit", limit);

        var products = new List<WarehouseProduct>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            products.Add(new WarehouseProduct(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return products;
    }

    public IReadOnlyList<WarehouseMovement> GetRecentMovements(int limit = 100)
    {
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Movement list size must be between 1 and 500.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.WarehouseMovementId, p.Name, m.OccurredUtc, m.QuantityDelta,
                m.MovementType, s.Name, COALESCE(m.SupplierReference, m.Reason, t.Reference),
                u.DisplayName
            FROM WarehouseMovements m
            JOIN Products p ON p.ProductId = m.ProductId
            JOIN Users u ON u.UserId = m.UserId
            LEFT JOIN Suppliers s ON s.SupplierId = m.SupplierId
            LEFT JOIN WarehouseTransfers t ON t.TransferId = m.TransferId
            ORDER BY m.OccurredUtc DESC, m.WarehouseMovementId DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var movements = new List<WarehouseMovement>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            movements.Add(new WarehouseMovement(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetString(7)));
        }

        return movements;
    }

    public WarehouseReceiptResult Receive(ReceiveWarehouseStockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateReceipt(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var product = GetTrackedProduct(connection, transaction, request.ProductId);
        EnsureWarehouseBalance(connection, transaction, request.ProductId);
        var previousQuantity = GetWarehouseQuantity(connection, transaction, request.ProductId);
        var newQuantity = checked(previousQuantity + request.Quantity);
        var supplierId = ProductCatalogStore.FindOrCreateSupplier(
            connection,
            transaction,
            request.SupplierName);
        if (supplierId is null)
        {
            throw new InvalidOperationException("A supplier is required for a warehouse receipt.");
        }

        using (var updateWarehouse = connection.CreateCommand())
        {
            updateWarehouse.Transaction = transaction;
            updateWarehouse.CommandText = """
                UPDATE WarehouseStock
                SET StockQuantity = $newQuantity
                WHERE ProductId = $productId AND StockQuantity = $previousQuantity;
                """;
            updateWarehouse.Parameters.AddWithValue("$newQuantity", newQuantity);
            updateWarehouse.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            updateWarehouse.Parameters.AddWithValue("$previousQuantity", previousQuantity);
            if (updateWarehouse.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The warehouse quantity changed. Refresh and try again.");
            }
        }

        using (var updateProduct = connection.CreateCommand())
        {
            updateProduct.Transaction = transaction;
            updateProduct.CommandText = """
                UPDATE Products
                SET PurchasePriceKes = $unitCost
                WHERE ProductId = $productId AND IsActive = 1 AND TracksStock = 1;
                """;
            updateProduct.Parameters.AddWithValue("$unitCost", request.UnitCostKes);
            updateProduct.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            if (updateProduct.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The product buying price could not be updated.");
            }
        }

        var reference = NormalizeReference(request.SupplierReference);
        using (var movement = connection.CreateCommand())
        {
            movement.Transaction = transaction;
            movement.CommandText = """
                INSERT INTO WarehouseMovements (
                    WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
                    MovementType, Reason, UserId, SupplierId, SupplierReference, UnitCostKes
                )
                VALUES (
                    $movementId, $productId, $occurredUtc, $quantity,
                    'supplier_receipt', 'Stock received into warehouse', $userId,
                    $supplierId, $supplierReference, $unitCost
                );
                """;
            movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
            movement.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            movement.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O"));
            movement.Parameters.AddWithValue("$quantity", request.Quantity);
            movement.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            movement.Parameters.AddWithValue("$supplierId", supplierId);
            movement.Parameters.AddWithValue(
                "$supplierReference",
                reference is null ? DBNull.Value : reference);
            movement.Parameters.AddWithValue("$unitCost", request.UnitCostKes);
            movement.ExecuteNonQuery();
        }

        transaction.Commit();
        return new WarehouseReceiptResult(
            request.ProductId,
            product.Name,
            request.SupplierName.Trim(),
            previousQuantity,
            newQuantity,
            request.UnitCostKes,
            reference);
    }

    public WarehouseTransferResult TransferToMainStore(TransferWarehouseStockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateTransfer(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var product = GetTrackedProduct(connection, transaction, request.ProductId);
        EnsureWarehouseBalance(connection, transaction, request.ProductId);
        var previousWarehouseQuantity = GetWarehouseQuantity(connection, transaction, request.ProductId);
        if (previousWarehouseQuantity < request.Quantity)
        {
            throw new InvalidOperationException(
                $"Only {previousWarehouseQuantity} unit(s) are available in the warehouse.");
        }

        var newWarehouseQuantity = previousWarehouseQuantity - request.Quantity;
        var newMainStoreQuantity = checked(product.MainStoreQuantity + request.Quantity);
        var occurredUtc = DateTimeOffset.UtcNow.ToString("O");
        var transferId = Guid.NewGuid();
        var reference = NormalizeReference(request.Reference);

        using (var updateWarehouse = connection.CreateCommand())
        {
            updateWarehouse.Transaction = transaction;
            updateWarehouse.CommandText = """
                UPDATE WarehouseStock
                SET StockQuantity = $newQuantity
                WHERE ProductId = $productId AND StockQuantity = $previousQuantity;
                """;
            updateWarehouse.Parameters.AddWithValue("$newQuantity", newWarehouseQuantity);
            updateWarehouse.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            updateWarehouse.Parameters.AddWithValue("$previousQuantity", previousWarehouseQuantity);
            if (updateWarehouse.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The warehouse quantity changed. Refresh and try again.");
            }
        }

        using (var updateStore = connection.CreateCommand())
        {
            updateStore.Transaction = transaction;
            updateStore.CommandText = """
                UPDATE Products
                SET StockQuantity = $newQuantity
                WHERE ProductId = $productId AND IsActive = 1
                    AND TracksStock = 1 AND StockQuantity = $previousQuantity;
                """;
            updateStore.Parameters.AddWithValue("$newQuantity", newMainStoreQuantity);
            updateStore.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            updateStore.Parameters.AddWithValue("$previousQuantity", product.MainStoreQuantity);
            if (updateStore.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The Main Store quantity changed. Refresh and try again.");
            }
        }

        using (var transfer = connection.CreateCommand())
        {
            transfer.Transaction = transaction;
            transfer.CommandText = """
                INSERT INTO WarehouseTransfers (TransferId, OccurredUtc, UserId, Reference)
                VALUES ($transferId, $occurredUtc, $userId, $reference);
                """;
            transfer.Parameters.AddWithValue("$transferId", transferId.ToString("D"));
            transfer.Parameters.AddWithValue("$occurredUtc", occurredUtc);
            transfer.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            transfer.Parameters.AddWithValue("$reference", reference is null ? DBNull.Value : reference);
            transfer.ExecuteNonQuery();
        }

        using (var line = connection.CreateCommand())
        {
            line.Transaction = transaction;
            line.CommandText = """
                INSERT INTO WarehouseTransferLines (
                    TransferLineId, TransferId, ProductId, ProductNameSnapshot, Quantity,
                    WarehouseBeforeQuantity, WarehouseAfterQuantity,
                    MainStoreBeforeQuantity, MainStoreAfterQuantity
                )
                VALUES (
                    $lineId, $transferId, $productId, $productName, $quantity,
                    $warehouseBefore, $warehouseAfter, $storeBefore, $storeAfter
                );
                """;
            line.Parameters.AddWithValue("$lineId", Guid.NewGuid().ToString("D"));
            line.Parameters.AddWithValue("$transferId", transferId.ToString("D"));
            line.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            line.Parameters.AddWithValue("$productName", product.Name);
            line.Parameters.AddWithValue("$quantity", request.Quantity);
            line.Parameters.AddWithValue("$warehouseBefore", previousWarehouseQuantity);
            line.Parameters.AddWithValue("$warehouseAfter", newWarehouseQuantity);
            line.Parameters.AddWithValue("$storeBefore", product.MainStoreQuantity);
            line.Parameters.AddWithValue("$storeAfter", newMainStoreQuantity);
            line.ExecuteNonQuery();
        }

        using (var movement = connection.CreateCommand())
        {
            movement.Transaction = transaction;
            movement.CommandText = """
                INSERT INTO WarehouseMovements (
                    WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
                    MovementType, Reason, UserId, TransferId
                )
                VALUES (
                    $movementId, $productId, $occurredUtc, $quantity,
                    'transfer_to_store', $reason, $userId, $transferId
                );
                """;
            movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
            movement.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            movement.Parameters.AddWithValue("$occurredUtc", occurredUtc);
            movement.Parameters.AddWithValue("$quantity", -request.Quantity);
            movement.Parameters.AddWithValue(
                "$reason",
                reference is null ? "Transferred to Main Store" : $"Transferred to Main Store: {reference}");
            movement.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            movement.Parameters.AddWithValue("$transferId", transferId.ToString("D"));
            movement.ExecuteNonQuery();
        }

        transaction.Commit();
        return new WarehouseTransferResult(
            transferId,
            request.ProductId,
            product.Name,
            previousWarehouseQuantity,
            newWarehouseQuantity,
            product.MainStoreQuantity,
            newMainStoreQuantity,
            reference);
    }

    private static void ValidateReceipt(ReceiveWarehouseStockRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required to receive warehouse stock.", nameof(request));
        }

        if (request.ProductId == Guid.Empty)
        {
            throw new ArgumentException("Choose a product to receive.", nameof(request));
        }

        if (request.Quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Received quantity must be greater than zero.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.SupplierName);
        if (request.SupplierName.Trim().Length > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier names cannot exceed 200 characters.");
        }

        ValidateReference(request.SupplierReference);
        if (request.UnitCostKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Unit cost cannot be negative.");
        }
    }

    private static void ValidateTransfer(TransferWarehouseStockRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required to transfer warehouse stock.", nameof(request));
        }

        if (request.ProductId == Guid.Empty)
        {
            throw new ArgumentException("Choose a product to transfer.", nameof(request));
        }

        if (request.Quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Transfer quantity must be greater than zero.");
        }

        ValidateReference(request.Reference);
    }

    private static void ValidateReference(string? reference)
    {
        if (!string.IsNullOrWhiteSpace(reference) && reference.Trim().Length > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(reference), "References cannot exceed 100 characters.");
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
            SELECT 1
            FROM Users
            WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new UnauthorizedAccessException("An active manager is required for warehouse operations.");
        }
    }

    private static (string Name, int MainStoreQuantity) GetTrackedProduct(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Name, StockQuantity
            FROM Products
            WHERE ProductId = $productId AND IsActive = 1 AND TracksStock = 1;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new KeyNotFoundException("The product no longer exists, is inactive, or does not track stock.");
        }

        return (reader.GetString(0), reader.GetInt32(1));
    }

    private static void EnsureWarehouseBalance(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO WarehouseStock (ProductId, StockQuantity)
            VALUES ($productId, 0)
            ON CONFLICT(ProductId) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        command.ExecuteNonQuery();
    }

    private static int GetWarehouseQuantity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT StockQuantity FROM WarehouseStock WHERE ProductId = $productId;";
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string? NormalizeReference(string? reference) =>
        string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
}
