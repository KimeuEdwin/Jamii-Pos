using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class StockAdjustmentStore
{
    private readonly SqliteDatabase _database;

    public StockAdjustmentStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public StockAdjustmentResult Adjust(AdjustStockRequest request)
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
                throw new InvalidOperationException("Services without stock tracking cannot be adjusted.");
            }

            productName = reader.GetString(0);
            previousStock = reader.GetInt32(1);
        }

        var newStock = checked(previousStock + request.QuantityDelta);
        if (newStock < 0)
        {
            throw new InvalidOperationException("This adjustment would make stock negative.");
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE Products
                SET StockQuantity = $newStock
                WHERE ProductId = $productId AND IsActive = 1
                    AND TracksStock = 1 AND StockQuantity = $previousStock;
                """;
            update.Parameters.AddWithValue("$newStock", newStock);
            update.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            update.Parameters.AddWithValue("$previousStock", previousStock);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The product stock changed. Refresh the list and try again.");
            }
        }

        var reason = FormatReason(request.Type, request.Reason);
        using (var movement = connection.CreateCommand())
        {
            movement.Transaction = transaction;
            movement.CommandText = """
                INSERT INTO StockMovements (
                    StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                    MovementType, Reason, UserId
                )
                VALUES ($movementId, $productId, $occurredUtc, $quantityDelta, 'adjustment', $reason, $userId);
                """;
            movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
            movement.Parameters.AddWithValue("$productId", request.ProductId.ToString("D"));
            movement.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O"));
            movement.Parameters.AddWithValue("$quantityDelta", request.QuantityDelta);
            movement.Parameters.AddWithValue("$reason", reason);
            movement.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            movement.ExecuteNonQuery();
        }

        transaction.Commit();
        return new StockAdjustmentResult(
            request.ProductId,
            productName,
            previousStock,
            newStock,
            request.QuantityDelta,
            reason);
    }

    private static void ValidateRequest(AdjustStockRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required to adjust stock.", nameof(request));
        }

        if (request.ProductId == Guid.Empty)
        {
            throw new ArgumentException("Choose a product to adjust.", nameof(request));
        }

        if (request.QuantityDelta == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Adjustment quantity cannot be zero.");
        }

        if (request.Type is StockAdjustmentType.Damaged or StockAdjustmentType.Lost
            && request.QuantityDelta > 0)
        {
            throw new ArgumentException("Damaged or lost stock adjustments must reduce quantity.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
        if (request.Reason.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Adjustment notes cannot exceed 300 characters.");
        }

        if (!Enum.IsDefined(request.Type))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Choose a valid adjustment type.");
        }
    }

    private static string FormatReason(StockAdjustmentType type, string reason)
    {
        var typeName = type switch
        {
            StockAdjustmentType.Damaged => "Damaged",
            StockAdjustmentType.Lost => "Lost",
            StockAdjustmentType.StockCountCorrection => "Stock count correction",
            StockAdjustmentType.Other => "Other adjustment",
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        return $"{typeName}: {reason.Trim()}";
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
            throw new UnauthorizedAccessException("An active manager is required to adjust stock.");
        }
    }
}
