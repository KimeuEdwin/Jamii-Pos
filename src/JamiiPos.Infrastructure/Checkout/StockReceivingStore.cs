using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class StockReceivingStore
{
    private readonly SqliteDatabase _database;

    public StockReceivingStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public StockReceiptResult Receive(ReceiveStockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);

        string productName;
        int previousStock;
        using (var product = connection.CreateCommand())
        {
            product.Transaction = transaction;
            product.CommandText = """
                SELECT Name, StockQuantity, TracksStock
                FROM Products
                WHERE ProductId = $productId AND IsActive = 1;
                """;
            product.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            using var reader = product.ExecuteReader();
            if (!reader.Read())
            {
                throw new KeyNotFoundException("The product no longer exists or is inactive.");
            }

            if (reader.GetInt32(2) != 1)
            {
                throw new InvalidOperationException("Services without stock tracking cannot receive inventory.");
            }

            productName = reader.GetString(0);
            previousStock = reader.GetInt32(1);
        }

        var newStock = checked(previousStock + request.Quantity);
        var supplierId = ProductCatalogStore.FindOrCreateSupplier(
            connection,
            transaction,
            request.SupplierName);
        if (supplierId is null)
        {
            throw new InvalidOperationException("A supplier is required for a stock receipt.");
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE Products
                SET StockQuantity = $newStock, PurchasePriceKes = $unitCost
                WHERE ProductId = $productId AND IsActive = 1 AND TracksStock = 1;
                """;
            update.Parameters.AddWithValue("$newStock", newStock);
            update.Parameters.AddWithValue("$unitCost", request.UnitCostKes);
            update.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            if (update.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The product stock could not be updated.");
            }
        }

        using (var movement = connection.CreateCommand())
        {
            movement.Transaction = transaction;
            movement.CommandText = """
                INSERT INTO StockMovements (
                    StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                    MovementType, Reason, UserId, SupplierId, SupplierReference, UnitCostKes
                )
                VALUES (
                    $movementId, $productId, $occurredUtc, $quantity,
                    'supplier_receipt', 'Stock received from supplier', $userId,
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
                string.IsNullOrWhiteSpace(request.SupplierReference)
                    ? DBNull.Value
                    : request.SupplierReference.Trim());
            movement.Parameters.AddWithValue("$unitCost", request.UnitCostKes);
            movement.ExecuteNonQuery();
        }

        transaction.Commit();
        return new StockReceiptResult(
            request.ProductId,
            productName,
            request.SupplierName.Trim(),
            previousStock,
            newStock,
            request.UnitCostKes,
            string.IsNullOrWhiteSpace(request.SupplierReference)
                ? null
                : request.SupplierReference.Trim());
    }

    private static void ValidateRequest(ReceiveStockRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required to receive stock.", nameof(request));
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

        if (!string.IsNullOrWhiteSpace(request.SupplierReference)
            && request.SupplierReference.Trim().Length > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier reference cannot exceed 100 characters.");
        }

        if (request.UnitCostKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Unit cost cannot be negative.");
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
            throw new UnauthorizedAccessException("An active manager is required to receive stock.");
        }
    }
}
