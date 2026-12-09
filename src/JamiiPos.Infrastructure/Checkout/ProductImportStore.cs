using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Microsoft.VisualBasic.FileIO;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class ProductImportStore
{
    private static readonly string[] RequiredHeaders =
    [
        "Name",
        "Category",
        "Barcode",
        "PurchasePriceKes",
        "SellingPriceKes",
        "StockQuantity",
        "ReorderLevel",
        "TracksStock",
        "SupplierName",
        "ProductId"
    ];

    private readonly SqliteDatabase _database;

    public ProductImportStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public ProductImportPreview PreviewCsv(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("The selected CSV file was not found.", filePath);
        }

        var rawRows = ReadCsv(filePath);
        return PreviewRows(rawRows, Path.GetFileName(filePath));
    }

    public ProductImportPreview PreviewExcel(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("The selected Excel file was not found.", filePath);
        }

        using var workbook = new XLWorkbook(filePath);
        var worksheet = workbook.Worksheets.FirstOrDefault()
            ?? throw new InvalidDataException("The Excel workbook has no worksheets.");
        var usedRange = worksheet.RangeUsed()
            ?? throw new InvalidDataException("The Excel worksheet is empty.");
        var headerRow = usedRange.FirstRow();
        var headers = headerRow.Cells(1, usedRange.ColumnCount())
            .Select(cell => cell.GetString().Trim())
            .ToArray();

        var rawRows = new List<string?[]>();
        for (var rowNumber = 2; rowNumber <= usedRange.LastRow().RowNumber(); rowNumber++)
        {
            var values = new string?[usedRange.ColumnCount()];
            for (var column = 1; column <= usedRange.ColumnCount(); column++)
            {
                values[column - 1] = worksheet.Cell(rowNumber, column).GetString();
            }

            rawRows.Add(values);
        }

        return PreviewRawTable(headers, rawRows, Path.GetFileName(filePath));
    }

    public ProductImportResult Import(
        Guid managerUserId,
        IReadOnlyList<ProductImportRow> validRows)
    {
        if (managerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(managerUserId));
        }

        ArgumentNullException.ThrowIfNull(validRows);
        using (var accessConnection = _database.OpenConnection())
        using (var accessTransaction = accessConnection.BeginTransaction())
        {
            EnsureManager(accessConnection, accessTransaction, managerUserId);
            accessTransaction.Commit();
        }

        if (validRows.Count == 0)
        {
            return new ProductImportResult(0, 0, 0);
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);

        var added = 0;
        var updated = 0;
        foreach (var row in validRows)
        {
            if (row.Error is not null)
            {
                continue;
            }

            var supplierId = FindOrCreateSupplier(
                connection,
                transaction,
                row.SupplierName);
            var existingId = FindExistingProductId(
                connection,
                transaction,
                row.ProductId,
                row.Barcode);

            if (existingId is Guid productId)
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
                update.Parameters.AddWithValue("$name", row.Name);
                update.Parameters.AddWithValue("$category", row.Category);
                update.Parameters.AddWithValue("$barcode", (object?)row.Barcode ?? DBNull.Value);
                update.Parameters.AddWithValue("$purchasePrice", row.PurchasePriceKes);
                update.Parameters.AddWithValue("$sellingPrice", row.SellingPriceKes);
                update.Parameters.AddWithValue("$reorderLevel", row.ReorderLevel);
                update.Parameters.AddWithValue("$tracksStock", row.TracksStock ? 1 : 0);
                update.Parameters.AddWithValue("$supplierId", (object?)supplierId ?? DBNull.Value);
                update.Parameters.AddWithValue("$productId", productId.ToString("D"));
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new InvalidOperationException($"Could not update imported product '{row.Name}'.");
                }

                updated++;
            }
            else
            {
                var insertedProductId = row.ProductId ?? Guid.NewGuid();
                using var insert = connection.CreateCommand();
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
                insert.Parameters.AddWithValue("$productId", insertedProductId.ToString("D"));
                insert.Parameters.AddWithValue("$name", row.Name);
                insert.Parameters.AddWithValue("$category", row.Category);
                insert.Parameters.AddWithValue("$barcode", (object?)row.Barcode ?? DBNull.Value);
                insert.Parameters.AddWithValue("$purchasePrice", row.PurchasePriceKes);
                insert.Parameters.AddWithValue("$sellingPrice", row.SellingPriceKes);
                insert.Parameters.AddWithValue("$stockQuantity", row.StockQuantity);
                insert.Parameters.AddWithValue("$reorderLevel", row.ReorderLevel);
                insert.Parameters.AddWithValue("$tracksStock", row.TracksStock ? 1 : 0);
                insert.Parameters.AddWithValue("$supplierId", (object?)supplierId ?? DBNull.Value);
                insert.ExecuteNonQuery();

                if (row.TracksStock && row.StockQuantity > 0)
                {
                    using var movement = connection.CreateCommand();
                    movement.Transaction = transaction;
                    movement.CommandText = """
                        INSERT INTO StockMovements (
                            StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                            MovementType, Reason, UserId
                        )
                        VALUES (
                            $movementId, $productId, $occurredUtc, $quantity,
                            'opening_balance', 'Opening quantity from spreadsheet import', $userId
                        );
                        """;
                    movement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                    movement.Parameters.AddWithValue("$productId", insertedProductId.ToString("D"));
                    movement.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O"));
                    movement.Parameters.AddWithValue("$quantity", row.StockQuantity);
                    movement.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
                    movement.ExecuteNonQuery();
                }

                added++;
            }
        }

        transaction.Commit();
        return new ProductImportResult(added, updated, 0);
    }

    private IReadOnlyList<string?[]> ReadCsv(string filePath)
    {
        using var parser = new TextFieldParser(filePath, Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true
        };
        parser.SetDelimiters(",");
        var result = new List<string?[]>();
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields();
            if (fields is not null)
            {
                result.Add(fields.Cast<string?>().ToArray());
            }
        }

        return result;
    }

    private ProductImportPreview PreviewRows(IReadOnlyList<string?[]> rawRows, string fileName)
    {
        if (rawRows.Count == 0)
        {
            throw new InvalidDataException("The CSV file is empty.");
        }

        var headers = rawRows[0].Select(value => value?.Trim() ?? string.Empty).ToArray();
        var dataRows = rawRows.Skip(1).ToArray();
        return PreviewRawTable(headers, dataRows, fileName);
    }

    private static ProductImportPreview PreviewRawTable(
        string[] headers,
        IReadOnlyList<string?[]> rawRows,
        string fileName)
    {
        var normalizedHeaders = headers
            .Select(NormalizeHeader)
            .ToArray();
        var required = RequiredHeaders.Select(NormalizeHeader).ToHashSet(StringComparer.Ordinal);
        var missing = required
            .Except(normalizedHeaders)
            .OrderBy(header => header)
            .ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException(
                $"Missing required columns: {string.Join(", ", missing.Select(UnnormalizeHeader))}");
        }

        var rows = new List<ProductImportRow>();
        for (var index = 0; index < rawRows.Count; index++)
        {
            var rawRow = rawRows[index];
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var column = 0; column < headers.Length && column < rawRow.Length; column++)
            {
                values[NormalizeHeader(headers[column])] = rawRow[column]?.Trim();
            }

            rows.Add(ValidateRow(index + 2, values));
        }

        var valid = rows.Count(row => row.Error is null);
        return new ProductImportPreview(fileName, rows, valid, rows.Count - valid);
    }

    private static ProductImportRow ValidateRow(
        int rowNumber,
        IReadOnlyDictionary<string, string?> values)
    {
        string Get(string header) =>
            values.TryGetValue(NormalizeHeader(header), out var value)
                ? value?.Trim() ?? string.Empty
                : string.Empty;

        var name = Get("Name");
        var category = Get("Category").ToLowerInvariant();
        var barcode = NullIfBlank(Get("Barcode"));
        var supplier = NullIfBlank(Get("SupplierName"));
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add("Name is required");
        }

        if (category is not ("books" or "stationery" or "paper" or "services"))
        {
            errors.Add("Category must be books, stationery, paper or services");
        }

        if (!TryParseNonNegativeLong(Get("PurchasePriceKes"), out var purchasePrice))
        {
            errors.Add("PurchasePriceKes must be a non-negative whole number");
        }

        if (!TryParseNonNegativeLong(Get("SellingPriceKes"), out var sellingPrice))
        {
            errors.Add("SellingPriceKes must be a non-negative whole number");
        }

        if (!TryParseNonNegativeInt(Get("StockQuantity"), out var stockQuantity))
        {
            errors.Add("StockQuantity must be a non-negative whole number");
        }

        if (!TryParseNonNegativeInt(Get("ReorderLevel"), out var reorderLevel))
        {
            errors.Add("ReorderLevel must be a non-negative whole number");
        }

        if (!TryParseBool(Get("TracksStock"), out var tracksStock))
        {
            errors.Add("TracksStock must be true/false or yes/no");
        }

        Guid? productId = null;
        var productIdText = Get("ProductId");
        if (!string.IsNullOrWhiteSpace(productIdText)
            && (!Guid.TryParse(productIdText, out var importedProductId) || importedProductId == Guid.Empty))
        {
            errors.Add("ProductId must be a valid GUID or left blank");
        }
        else if (Guid.TryParse(productIdText, out var validImportedProductId))
        {
            productId = validImportedProductId;
        }

        if (tracksStock && stockQuantity < 0)
        {
            errors.Add("StockQuantity cannot be negative");
        }

        if (!tracksStock && stockQuantity != 0)
        {
            errors.Add("Untracked services must have StockQuantity = 0");
        }

        return new ProductImportRow(
            rowNumber,
            productId,
            name,
            category,
            barcode,
            purchasePrice,
            sellingPrice,
            stockQuantity,
            reorderLevel,
            tracksStock,
            supplier,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    private static bool TryParseNonNegativeLong(string text, out long value)
    {
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= 0;
    }

    private static bool TryParseNonNegativeInt(string text, out int value)
    {
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= 0;
    }

    private static bool TryParseBool(string text, out bool value)
    {
        value = false;
        if (bool.TryParse(text, out value))
        {
            return true;
        }

        if (string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(text, "no", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        return false;
    }

    private static string NormalizeHeader(string header) =>
        new(header.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string UnnormalizeHeader(string header) =>
        RequiredHeaders.FirstOrDefault(required =>
            NormalizeHeader(required) == header,
            header);

    private static string? NullIfBlank(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid? FindExistingProductId(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid? productId,
        string? barcode)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (productId is Guid id)
        {
            command.CommandText = "SELECT ProductId FROM Products WHERE ProductId = $id AND IsActive = 1;";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
        }
        else if (!string.IsNullOrWhiteSpace(barcode))
        {
            command.CommandText = "SELECT ProductId FROM Products WHERE Barcode = $barcode AND IsActive = 1;";
            command.Parameters.AddWithValue("$barcode", barcode);
        }
        else
        {
            return null;
        }

        var result = command.ExecuteScalar();
        return result is null ? null : Guid.Parse((string)result);
    }

    private static string? FindOrCreateSupplier(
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
        if (find.ExecuteScalar() is string supplierId)
        {
            return supplierId;
        }

        supplierId = Guid.NewGuid().ToString("D");
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO Suppliers (SupplierId, Name) VALUES ($id, $name);";
        insert.Parameters.AddWithValue("$id", supplierId);
        insert.Parameters.AddWithValue("$name", supplierName.Trim());
        insert.ExecuteNonQuery();
        return supplierId;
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
            throw new UnauthorizedAccessException("An active manager must import products.");
        }
    }
}
