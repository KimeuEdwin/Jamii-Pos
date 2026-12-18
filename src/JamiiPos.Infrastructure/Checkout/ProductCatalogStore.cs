using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class ProductCatalogStore : IProductCatalogStore
{
    private readonly SqliteDatabase _database;

    public ProductCatalogStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<CatalogProduct> FindProducts(string? query = null, int limit = 250)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Product list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.ProductId, p.Name, p.Category, p.Barcode, p.PurchasePriceKes,
                p.SellingPriceKes, p.StockQuantity, p.ReorderLevel, p.TracksStock, s.Name
            FROM Products p
            LEFT JOIN Suppliers s ON s.SupplierId = p.SupplierId
            WHERE p.IsActive = 1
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

        var products = new List<CatalogProduct>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            products.Add(new CatalogProduct(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt32(8) == 1,
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return products;
    }

    public IReadOnlyList<CatalogProduct> FindLowStockProducts(int limit = 1000)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Product list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.ProductId, p.Name, p.Category, p.Barcode, p.PurchasePriceKes,
                p.SellingPriceKes, p.StockQuantity, p.ReorderLevel, p.TracksStock, s.Name
            FROM Products p
            LEFT JOIN Suppliers s ON s.SupplierId = p.SupplierId
            WHERE p.IsActive = 1 AND p.TracksStock = 1
                AND p.StockQuantity <= p.ReorderLevel
            ORDER BY (p.ReorderLevel - p.StockQuantity) DESC, p.Name COLLATE NOCASE
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var products = new List<CatalogProduct>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            products.Add(new CatalogProduct(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt32(8) == 1,
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return products;
    }

    public CatalogProduct SaveProduct(SaveProductRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        var productId = request.ProductId ?? Guid.NewGuid();
        if (request.ProductId is not null && !request.TracksStock)
        {
            var currentStock = FindCurrentStock(connection, transaction, productId);
            if (currentStock is null)
            {
                throw new KeyNotFoundException("The product no longer exists or is inactive.");
            }

            if (currentStock > 0)
            {
                throw new InvalidOperationException(
                    "A product with stock on hand cannot be changed to untracked. Record stock adjustments first.");
            }
        }

        var supplierId = FindOrCreateSupplier(connection, transaction, request.SupplierName);

        if (request.ProductId is null)
        {
            var openingQuantity = request.OpeningStockQuantity ?? 0;
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO Products (
                        ProductId, Name, Category, Barcode, PurchasePriceKes, SellingPriceKes,
                        StockQuantity, ReorderLevel, TracksStock, SupplierId
                    )
                    VALUES (
                        $productId, $name, $category, $barcode, $purchasePrice, $sellingPrice,
                        $stockQuantity, $reorderLevel, $tracksStock, $supplierId
                    );
                    """;
                AddProductParameters(insert, productId, request, openingQuantity, supplierId);
                insert.ExecuteNonQuery();
            }

            if (request.TracksStock && openingQuantity > 0)
            {
                using var movement = connection.CreateCommand();
                movement.Transaction = transaction;
                movement.CommandText = """
                    INSERT INTO StockMovements (
                        StockMovementId, ProductId, OccurredUtc, QuantityDelta, MovementType, Reason
                    )
                    VALUES (
                        $movementId, $productId, $occurredUtc, $quantity, 'opening_balance',
                        'Opening quantity entered during product setup'
                    );
                    """;
                movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                movement.Parameters.AddWithValue("$productId", productId.ToString("D"));
                movement.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O"));
                movement.Parameters.AddWithValue("$quantity", openingQuantity);
                movement.ExecuteNonQuery();
            }
        }
        else
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE Products
                SET Name = $name,
                    Category = $category,
                    Barcode = $barcode,
                    PurchasePriceKes = $purchasePrice,
                    SellingPriceKes = $sellingPrice,
                    ReorderLevel = $reorderLevel,
                    TracksStock = $tracksStock,
                    SupplierId = $supplierId
                WHERE ProductId = $productId AND IsActive = 1;
                """;
            AddProductParameters(update, productId, request, openingQuantity: null, supplierId);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new KeyNotFoundException("The product no longer exists or is inactive.");
            }
        }

        var savedProduct = FindProduct(connection, transaction, productId);
        transaction.Commit();
        return savedProduct;
    }

    private static void ValidateRequest(SaveProductRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        if (request.Name.Trim().Length > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Product names cannot exceed 200 characters.");
        }

        if (request.Category is not ("books" or "stationery" or "paper" or "services"))
        {
            throw new ArgumentException("Choose a valid product category.", nameof(request));
        }

        if (request.PurchasePriceKes < 0 || request.SellingPriceKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Prices cannot be negative.");
        }

        if (request.ReorderLevel < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Reorder level cannot be negative.");
        }

        if (request.ProductId is null)
        {
            if (request.OpeningStockQuantity is null or < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    "A new product needs a non-negative opening quantity.");
            }

            if (!request.TracksStock && request.OpeningStockQuantity != 0)
            {
                throw new ArgumentException("A product without stock tracking must start with zero stock.", nameof(request));
            }
        }
        else if (request.OpeningStockQuantity is not null)
        {
            throw new ArgumentException("Existing stock must be changed through stock receiving or adjustment.", nameof(request));
        }

        if (!string.IsNullOrWhiteSpace(request.Barcode) && request.Barcode.Trim().Length > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Barcode or ISBN cannot exceed 100 characters.");
        }

        if (!string.IsNullOrWhiteSpace(request.SupplierName) && request.SupplierName.Trim().Length > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Supplier names cannot exceed 200 characters.");
        }
    }

    private static void AddProductParameters(
        SqliteCommand command,
        Guid productId,
        SaveProductRequest request,
        int? openingQuantity,
        string? supplierId)
    {
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        command.Parameters.AddWithValue("$name", request.Name.Trim());
        command.Parameters.AddWithValue("$category", request.Category);
        command.Parameters.AddWithValue(
            "$barcode",
            string.IsNullOrWhiteSpace(request.Barcode) ? DBNull.Value : request.Barcode.Trim());
        command.Parameters.AddWithValue("$purchasePrice", request.PurchasePriceKes);
        command.Parameters.AddWithValue("$sellingPrice", request.SellingPriceKes);
        if (openingQuantity is not null)
        {
            command.Parameters.AddWithValue("$stockQuantity", openingQuantity.Value);
        }

        command.Parameters.AddWithValue("$reorderLevel", request.ReorderLevel);
        command.Parameters.AddWithValue("$tracksStock", request.TracksStock ? 1 : 0);
        command.Parameters.AddWithValue("$supplierId", (object?)supplierId ?? DBNull.Value);
    }

    internal static string? FindOrCreateSupplier(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string? supplierName)
    {
        if (string.IsNullOrWhiteSpace(supplierName))
        {
            return null;
        }

        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT SupplierId FROM Suppliers WHERE Name = $name COLLATE NOCASE;";
        find.Parameters.AddWithValue("$name", supplierName.Trim());
        if (find.ExecuteScalar() is string existingId)
        {
            return existingId;
        }

        var supplierId = Guid.NewGuid().ToString("D");
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO Suppliers (SupplierId, Name) VALUES ($id, $name);";
        insert.Parameters.AddWithValue("$id", supplierId);
        insert.Parameters.AddWithValue("$name", supplierName.Trim());
        insert.ExecuteNonQuery();
        return supplierId;
    }

    private static CatalogProduct FindProduct(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT p.ProductId, p.Name, p.Category, p.Barcode, p.PurchasePriceKes,
                p.SellingPriceKes, p.StockQuantity, p.ReorderLevel, p.TracksStock, s.Name
            FROM Products p
            LEFT JOIN Suppliers s ON s.SupplierId = p.SupplierId
            WHERE p.ProductId = $productId;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidDataException("The saved product could not be reloaded.");
        }

        return new CatalogProduct(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt64(4),
            reader.GetInt64(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetInt32(8) == 1,
            reader.IsDBNull(9) ? null : reader.GetString(9));
    }

    private static int? FindCurrentStock(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid productId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT StockQuantity
            FROM Products
            WHERE ProductId = $productId AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        var result = command.ExecuteScalar();
        return result is null ? null : Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }
}
