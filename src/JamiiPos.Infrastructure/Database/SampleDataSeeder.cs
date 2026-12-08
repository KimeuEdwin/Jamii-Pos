using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.VisualBasic.FileIO;

namespace JamiiPos.Infrastructure.Database;

internal static class SampleDataSeeder
{
    public static void SeedProductsIfEmpty(SqliteConnection connection)
    {
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM Products;";
            if (Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
            {
                return;
            }
        }

        var assembly = typeof(SampleDataSeeder).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .Single(name => name.EndsWith(".Database.SampleProducts.csv", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("The embedded sample product list could not be loaded.");
        using var parser = new TextFieldParser(stream, Encoding.UTF8, detectEncoding: true)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true
        };
        parser.SetDelimiters(",");

        var headers = parser.ReadFields()
            ?? throw new InvalidDataException("The sample product list has no header row.");
        var expectedHeaders = new[]
        {
            "ProductId", "Name", "Category", "Barcode", "PurchasePriceKes",
            "SellingPriceKes", "StockQuantity", "ReorderLevel", "TracksStock", "SupplierName"
        };
        if (!headers.SequenceEqual(expectedHeaders, StringComparer.Ordinal))
        {
            throw new InvalidDataException("The sample product list has unexpected columns.");
        }

        using var transaction = connection.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToString("O");
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields()
                ?? throw new InvalidDataException("A sample product row could not be read.");
            if (fields.Length != expectedHeaders.Length)
            {
                throw new InvalidDataException("A sample product row has the wrong number of columns.");
            }

            var productId = Guid.Parse(fields[0]).ToString("D");
            var name = fields[1];
            var category = fields[2];
            var barcode = fields[3];
            var purchasePrice = ParseNonNegativeInt(fields[4], "purchase price");
            var sellingPrice = ParseNonNegativeInt(fields[5], "selling price");
            var stock = ParseNonNegativeInt(fields[6], "stock quantity");
            var reorderLevel = ParseNonNegativeInt(fields[7], "reorder level");
            var tracksStock = bool.Parse(fields[8]);
            var supplierId = FindOrCreateSupplier(connection, transaction, fields[9]);

            if (!tracksStock && stock != 0)
            {
                throw new InvalidDataException($"Untracked service '{name}' cannot have a stock quantity.");
            }

            using (var insertProduct = connection.CreateCommand())
            {
                insertProduct.Transaction = transaction;
                insertProduct.CommandText = """
                    INSERT INTO Products (
                        ProductId, Name, Category, Barcode, PurchasePriceKes, SellingPriceKes,
                        StockQuantity, ReorderLevel, TracksStock, SupplierId
                    )
                    VALUES (
                        $productId, $name, $category, $barcode, $purchasePrice, $sellingPrice,
                        $stock, $reorderLevel, $tracksStock, $supplierId
                    );
                    """;
                insertProduct.Parameters.AddWithValue("$productId", productId);
                insertProduct.Parameters.AddWithValue("$name", name);
                insertProduct.Parameters.AddWithValue("$category", category);
                insertProduct.Parameters.AddWithValue("$barcode", barcode);
                insertProduct.Parameters.AddWithValue("$purchasePrice", purchasePrice);
                insertProduct.Parameters.AddWithValue("$sellingPrice", sellingPrice);
                insertProduct.Parameters.AddWithValue("$stock", stock);
                insertProduct.Parameters.AddWithValue("$reorderLevel", reorderLevel);
                insertProduct.Parameters.AddWithValue("$tracksStock", tracksStock ? 1 : 0);
                insertProduct.Parameters.AddWithValue("$supplierId", (object?)supplierId ?? DBNull.Value);
                insertProduct.ExecuteNonQuery();
            }

            if (tracksStock && stock > 0)
            {
                using var insertMovement = connection.CreateCommand();
                insertMovement.Transaction = transaction;
                insertMovement.CommandText = """
                    INSERT INTO StockMovements (
                        StockMovementId, ProductId, OccurredUtc, QuantityDelta, MovementType, Reason
                    )
                    VALUES ($movementId, $productId, $occurredUtc, $quantity, 'opening_balance', 'Sample data');
                    """;
                insertMovement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                insertMovement.Parameters.AddWithValue("$productId", productId);
                insertMovement.Parameters.AddWithValue("$occurredUtc", now);
                insertMovement.Parameters.AddWithValue("$quantity", stock);
                insertMovement.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    private static string? FindOrCreateSupplier(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string supplierName)
    {
        if (string.IsNullOrWhiteSpace(supplierName))
        {
            return null;
        }

        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT SupplierId FROM Suppliers WHERE Name = $name;";
        find.Parameters.AddWithValue("$name", supplierName);
        if (find.ExecuteScalar() is string existingId)
        {
            return existingId;
        }

        var supplierId = Guid.NewGuid().ToString("D");
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO Suppliers (SupplierId, Name) VALUES ($id, $name);";
        insert.Parameters.AddWithValue("$id", supplierId);
        insert.Parameters.AddWithValue("$name", supplierName);
        insert.ExecuteNonQuery();
        return supplierId;
    }

    private static int ParseNonNegativeInt(string value, string fieldName)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
            || result < 0)
        {
            throw new InvalidDataException($"Sample product {fieldName} must be a non-negative whole number.");
        }

        return result;
    }
}
