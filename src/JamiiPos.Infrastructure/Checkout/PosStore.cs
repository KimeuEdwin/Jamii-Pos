using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using JamiiPos.Domain.Calculations;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class PosStore : IPosStore
{
    private const int PinIterations = 310_000;
    private const int PinSaltSize = 16;
    private const int PinHashSize = 32;
    private readonly SqliteDatabase _database;

    public PosStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public bool HasUsers()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM Users WHERE IsActive = 1);";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    public long GetManagerDiscountThresholdKes()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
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

    public PosUser CreateInitialManager(string displayName, string pin)
    {
        ValidateDisplayName(displayName);
        ValidatePin(pin);
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var existingUsers = connection.CreateCommand())
        {
            existingUsers.Transaction = transaction;
            existingUsers.CommandText = "SELECT EXISTS(SELECT 1 FROM Users);";
            if (Convert.ToInt32(existingUsers.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
            {
                throw new InvalidOperationException("The initial manager can only be created before any users exist.");
            }
        }

        var user = InsertUser(connection, transaction, displayName, pin, PosUserRole.Manager);
        transaction.Commit();
        return user;
    }

    public PosUser CreateUser(Guid managerUserId, string displayName, string pin, PosUserRole role)
    {
        ValidateDisplayName(displayName);
        ValidatePin(pin);
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        var user = InsertUser(connection, transaction, displayName, pin, role);
        transaction.Commit();
        return user;
    }

    public PosUser? Authenticate(string displayName, string pin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ValidatePin(pin);

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT UserId, DisplayName, Role, PinSalt, PinHash
            FROM Users
            WHERE DisplayName = $displayName COLLATE NOCASE AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$displayName", displayName.Trim());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var salt = (byte[])reader["PinSalt"];
        var savedHash = (byte[])reader["PinHash"];
        var candidateHash = HashPin(pin, salt);
        if (!CryptographicOperations.FixedTimeEquals(candidateHash, savedHash))
        {
            return null;
        }

        return new PosUser(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            ParseRole(reader.GetString(2)));
    }

    public PosUser? VerifyCredentials(string displayName, string pin) =>
        Authenticate(displayName, pin);

    public IReadOnlyList<ProductLookupResult> SearchProducts(string query, int limit = 30)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Search results must be between 1 and 100.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ProductId, Name, Category, Barcode, SellingPriceKes, StockQuantity, TracksStock
            FROM Products
            WHERE IsActive = 1
                AND (instr(lower(Name), lower($query)) > 0 OR Barcode = $query)
            ORDER BY CASE WHEN Barcode = $query THEN 0 ELSE 1 END, Name COLLATE NOCASE
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$query", query.Trim());
        command.Parameters.AddWithValue("$limit", limit);

        var products = new List<ProductLookupResult>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            products.Add(new ProductLookupResult(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4),
                reader.GetInt32(5),
                reader.GetInt32(6) == 1));
        }

        return products;
    }

    public ReceiptSnapshot? FindReceipt(string receiptNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptNumber);
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.SaleId, s.ReceiptNumber, s.OccurredUtc, u.DisplayName,
                s.SubtotalKes, s.LineDiscountKes, s.SaleDiscountKes, s.TotalKes,
                p.Method, p.AmountKes, p.ChangeKes
            FROM Sales s
            JOIN Users u ON u.UserId = s.UserId
            JOIN Payments p ON p.SaleId = s.SaleId
            WHERE s.ReceiptNumber = $receiptNumber AND s.DocumentType = 'sale'
                AND NOT EXISTS (
                    SELECT 1 FROM SalesDocuments d
                    WHERE d.SaleId = s.SaleId AND d.DocumentType = 'invoice'
                )
            ORDER BY p.rowid
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$receiptNumber", receiptNumber.Trim());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var saleId = Guid.Parse(reader.GetString(0));
        var receipt = new ReceiptSnapshot(
            saleId,
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.None),
            reader.GetString(3),
            string.Empty,
            string.Empty,
            string.Empty,
            reader.GetInt64(4),
            reader.GetInt64(5),
            reader.GetInt64(6),
            reader.GetInt64(7),
            reader.GetString(8),
            reader.GetInt64(9),
            reader.GetInt64(10),
            []);

        reader.Close();
        using (var settings = connection.CreateCommand())
        {
            settings.CommandText = """
                SELECT
                    COALESCE((SELECT Value FROM AppSettings WHERE Key = 'shop_name'), ''),
                    COALESCE((SELECT Value FROM AppSettings WHERE Key = 'shop_address'), ''),
                    COALESCE((SELECT Value FROM AppSettings WHERE Key = 'shop_phone'), '');
                """;
            using var settingReader = settings.ExecuteReader();
            if (!settingReader.Read())
            {
                throw new InvalidDataException("Shop receipt settings could not be read.");
            }

            receipt = receipt with
            {
                ShopName = settingReader.GetString(0),
                ShopAddress = settingReader.GetString(1),
                ShopPhone = settingReader.GetString(2)
            };
        }

        var lines = new List<ReceiptLineSnapshot>();
        using (var saleLines = connection.CreateCommand())
        {
            saleLines.CommandText = """
                SELECT ProductNameSnapshot, Quantity, UnitPriceKes, DiscountKes, LineTotalKes
                FROM SaleLines
                WHERE SaleId = $saleId
                ORDER BY rowid;
                """;
            saleLines.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
            using var lineReader = saleLines.ExecuteReader();
            while (lineReader.Read())
            {
                lines.Add(new ReceiptLineSnapshot(
                    lineReader.GetString(0),
                    lineReader.GetInt32(1),
                    lineReader.GetInt64(2),
                    lineReader.GetInt64(3),
                    lineReader.GetInt64(4)));
            }
        }

        if (lines.Count == 0)
        {
            throw new InvalidDataException($"Receipt {receiptNumber} has no saved sale lines.");
        }

        return receipt with { Lines = lines };
    }

    public CompletedSale CompleteCashSale(CashSaleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new ArgumentException("A sale must contain at least one product.", nameof(request));
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        EnsureActiveUser(connection, transaction, request.CashierUserId);
        if (request.RequestId == Guid.Empty)
        {
            throw new ArgumentException("Sale request ID cannot be empty.", nameof(request));
        }

        if (request.RequestId is Guid requestId)
        {
            var fingerprint = CreateSaleFingerprint(request);
            var existingSale = FindSaleByRequestId(
                connection,
                transaction,
                requestId,
                request.CashierUserId,
                fingerprint);
            if (existingSale is not null)
            {
                transaction.Commit();
                return existingSale;
            }
        }

        var preparedLines = new List<PreparedLine>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(request), "Product quantities must be greater than zero.");
            }

            var product = GetProduct(connection, transaction, line.ProductId);
            if (product is null)
            {
                throw new InvalidOperationException("A product in this sale is no longer available.");
            }

            if (product.TracksStock && line.Quantity > product.StockQuantity)
            {
                throw new InvalidOperationException($"There is not enough stock for {product.Name}.");
            }

            var lineTotal = checked((long)line.Quantity * product.SellingPriceKes);
            if (line.DiscountKes < 0 || line.DiscountKes > lineTotal)
            {
                throw new ArgumentOutOfRangeException(nameof(request), $"The discount for {product.Name} is invalid.");
            }

            preparedLines.Add(new PreparedLine(product, line.Quantity, line.DiscountKes));
        }

        var totals = SaleCalculator.Calculate(
            preparedLines.Select(line =>
                new SaleLineInput(line.Quantity, line.Product.SellingPriceKes, line.DiscountKes)),
            request.SaleDiscountKes);

        if (totals.TotalKes <= 0)
        {
            throw new InvalidOperationException("A cash sale total must be greater than zero.");
        }

        if (request.CashTenderedKes < totals.TotalKes)
        {
            throw new InvalidOperationException("Cash tendered is less than the sale total.");
        }

        var managerThreshold = GetManagerDiscountThreshold(connection, transaction);
        if (checked(totals.LineDiscountKes + totals.SaleDiscountKes) > managerThreshold)
        {
            if (request.ManagerApproverUserId is not Guid approverId
                || string.IsNullOrWhiteSpace(request.ManagerApproverPin))
            {
                throw new UnauthorizedAccessException("A manager PIN is required for this discount.");
            }

            EnsureManagerPin(connection, transaction, approverId, request.ManagerApproverPin);
        }

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var receiptNumber = CreateReceiptNumber(connection, transaction, businessDate);
        var saleId = Guid.NewGuid();

        using (var sale = connection.CreateCommand())
        {
            sale.Transaction = transaction;
            sale.CommandText = """
                INSERT INTO Sales (
                    SaleId, ReceiptNumber, OccurredUtc, BusinessDate, UserId, DocumentType,
                    SubtotalKes, LineDiscountKes, SaleDiscountKes, TotalKes,
                    ClientRequestId, RequestFingerprint
                )
                VALUES (
                    $saleId, $receiptNumber, $occurredUtc, $businessDate, $userId, 'sale',
                    $subtotal, $lineDiscount, $saleDiscount, $total,
                    $clientRequestId, $requestFingerprint
                );
                """;
            sale.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
            sale.Parameters.AddWithValue("$receiptNumber", receiptNumber);
            sale.Parameters.AddWithValue("$occurredUtc", now.ToString("O"));
            sale.Parameters.AddWithValue("$businessDate", businessDate);
            sale.Parameters.AddWithValue("$userId", request.CashierUserId.ToString("D"));
            sale.Parameters.AddWithValue("$subtotal", totals.SubtotalKes);
            sale.Parameters.AddWithValue("$lineDiscount", totals.LineDiscountKes);
            sale.Parameters.AddWithValue("$saleDiscount", totals.SaleDiscountKes);
            sale.Parameters.AddWithValue("$total", totals.TotalKes);
            sale.Parameters.AddWithValue(
                "$clientRequestId",
                request.RequestId?.ToString("D") ?? (object)DBNull.Value);
            sale.Parameters.AddWithValue(
                "$requestFingerprint",
                request.RequestId is null
                    ? DBNull.Value
                    : CreateSaleFingerprint(request));
            sale.ExecuteNonQuery();
        }

        foreach (var line in preparedLines)
        {
            var lineTotal = checked((long)line.Quantity * line.Product.SellingPriceKes - line.DiscountKes);
            using (var saleLine = connection.CreateCommand())
            {
                saleLine.Transaction = transaction;
                saleLine.CommandText = """
                    INSERT INTO SaleLines (
                        SaleLineId, SaleId, ProductId, ProductNameSnapshot, Quantity,
                        UnitPriceKes, DiscountKes, LineTotalKes
                    )
                    VALUES (
                        $saleLineId, $saleId, $productId, $productName, $quantity,
                        $unitPrice, $discount, $lineTotal
                    );
                    """;
                saleLine.Parameters.AddWithValue("$saleLineId", Guid.NewGuid().ToString("D"));
                saleLine.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
                saleLine.Parameters.AddWithValue("$productId", line.Product.ProductId.ToString("D"));
                saleLine.Parameters.AddWithValue("$productName", line.Product.Name);
                saleLine.Parameters.AddWithValue("$quantity", line.Quantity);
                saleLine.Parameters.AddWithValue("$unitPrice", line.Product.SellingPriceKes);
                saleLine.Parameters.AddWithValue("$discount", line.DiscountKes);
                saleLine.Parameters.AddWithValue("$lineTotal", lineTotal);
                saleLine.ExecuteNonQuery();
            }

            if (line.Product.TracksStock)
            {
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

                using var stockMovement = connection.CreateCommand();
                stockMovement.Transaction = transaction;
                stockMovement.CommandText = """
                    INSERT INTO StockMovements (
                        StockMovementId, ProductId, OccurredUtc, QuantityDelta,
                        MovementType, UserId, SaleId
                    )
                    VALUES ($movementId, $productId, $occurredUtc, $quantityDelta, 'sale', $userId, $saleId);
                    """;
                stockMovement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                stockMovement.Parameters.AddWithValue("$productId", line.Product.ProductId.ToString("D"));
                stockMovement.Parameters.AddWithValue("$occurredUtc", now.ToString("O"));
                stockMovement.Parameters.AddWithValue("$quantityDelta", -line.Quantity);
                stockMovement.Parameters.AddWithValue("$userId", request.CashierUserId.ToString("D"));
                stockMovement.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
                stockMovement.ExecuteNonQuery();
            }
        }

        var changeKes = request.CashTenderedKes - totals.TotalKes;
        using (var payment = connection.CreateCommand())
        {
            payment.Transaction = transaction;
            payment.CommandText = """
                INSERT INTO Payments (
                    PaymentId, SaleId, Method, Direction, AmountKes, ChangeKes,
                    OccurredUtc, BusinessDate, UserId
                )
                VALUES (
                    $paymentId, $saleId, 'cash', 'in', $amount, $change,
                    $occurredUtc, $businessDate, $userId
                );
                """;
            payment.Parameters.AddWithValue("$paymentId", Guid.NewGuid().ToString("D"));
            payment.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
            payment.Parameters.AddWithValue("$amount", request.CashTenderedKes);
            payment.Parameters.AddWithValue("$change", changeKes);
            payment.Parameters.AddWithValue("$occurredUtc", now.ToString("O"));
            payment.Parameters.AddWithValue("$businessDate", businessDate);
            payment.Parameters.AddWithValue("$userId", request.CashierUserId.ToString("D"));
            payment.ExecuteNonQuery();
        }

        transaction.Commit();
        return new CompletedSale(
            saleId,
            receiptNumber,
            totals.SubtotalKes,
            totals.LineDiscountKes,
            totals.SaleDiscountKes,
            totals.TotalKes,
            request.CashTenderedKes,
            changeKes);
    }

    public int GetStockQuantity(Guid productId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT StockQuantity FROM Products WHERE ProductId = $productId;";
        command.Parameters.AddWithValue("$productId", productId.ToString("D"));
        var result = command.ExecuteScalar();
        return result is null
            ? throw new KeyNotFoundException("The product was not found.")
            : Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static CompletedSale? FindSaleByRequestId(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid requestId,
        Guid cashierUserId,
        string requestFingerprint)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT s.SaleId, s.ReceiptNumber, s.SubtotalKes, s.LineDiscountKes,
                s.SaleDiscountKes, s.TotalKes, p.AmountKes, p.ChangeKes,
                s.UserId, s.RequestFingerprint
            FROM Sales s
            JOIN Payments p ON p.SaleId = s.SaleId
            WHERE s.ClientRequestId = $requestId
                AND s.DocumentType = 'sale'
                AND p.Method = 'cash'
                AND p.Direction = 'in';
            """;
        command.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        if (reader.GetString(8) != cashierUserId.ToString("D")
            || reader.IsDBNull(9)
            || !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(reader.GetString(9)),
                Convert.FromHexString(requestFingerprint)))
        {
            throw new InvalidOperationException(
                "This sale request ID was already used for a different request.");
        }

        return new CompletedSale(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetInt64(4),
            reader.GetInt64(5),
            reader.GetInt64(6),
            reader.GetInt64(7));
    }

    private static string CreateSaleFingerprint(CashSaleRequest request)
    {
        var source = new StringBuilder()
            .Append(request.CashierUserId.ToString("D"))
            .Append('|')
            .Append(request.SaleDiscountKes.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(request.CashTenderedKes.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(request.ManagerApproverUserId?.ToString("D") ?? string.Empty);
        foreach (var line in request.Lines)
        {
            source.Append('|')
                .Append(line.ProductId.ToString("D"))
                .Append(':')
                .Append(line.Quantity.ToString(CultureInfo.InvariantCulture))
                .Append(':')
                .Append(line.DiscountKes.ToString(CultureInfo.InvariantCulture));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString())));
    }

    private static ProductData? GetProduct(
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
        if (!reader.Read())
        {
            return null;
        }

        return new ProductData(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetInt32(3),
            reader.GetInt32(4) == 1);
    }

    private static PosUser InsertUser(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string displayName,
        string pin,
        PosUserRole role)
    {
        var userId = Guid.NewGuid();
        var salt = RandomNumberGenerator.GetBytes(PinSaltSize);
        var hash = HashPin(pin, salt);
        using (var duplicateName = connection.CreateCommand())
        {
            duplicateName.Transaction = transaction;
            duplicateName.CommandText = """
                SELECT EXISTS(
                    SELECT 1 FROM Users WHERE DisplayName = $displayName COLLATE NOCASE
                );
                """;
            duplicateName.Parameters.AddWithValue("$displayName", displayName.Trim());
            if (Convert.ToInt32(duplicateName.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
            {
                throw new InvalidOperationException("A user with that name already exists.");
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Users (UserId, DisplayName, Role, PinSalt, PinHash)
            VALUES ($userId, $displayName, $role, $salt, $hash);
            """;
        command.Parameters.AddWithValue("$userId", userId.ToString("D"));
        command.Parameters.AddWithValue("$displayName", displayName.Trim());
        command.Parameters.AddWithValue("$role", FormatRole(role));
        command.Parameters.AddWithValue("$salt", salt);
        command.Parameters.AddWithValue("$hash", hash);
        command.ExecuteNonQuery();
        return new PosUser(userId, displayName.Trim(), role);
    }

    private static void EnsureActiveUser(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid userId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM Users WHERE UserId = $userId AND IsActive = 1;";
        command.Parameters.AddWithValue("$userId", userId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new InvalidOperationException("The cashier account is no longer active.");
        }
    }

    private static void EnsureManager(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid userId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM Users WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;";
        command.Parameters.AddWithValue("$userId", userId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new UnauthorizedAccessException("An active manager must approve this action.");
        }
    }

    internal static void EnsureManagerPin(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid userId,
        string pin)
    {
        ValidatePin(pin);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT PinSalt, PinHash
            FROM Users
            WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$userId", userId.ToString("D"));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new UnauthorizedAccessException("An active manager must approve this action.");
        }

        var salt = (byte[])reader["PinSalt"];
        var savedHash = (byte[])reader["PinHash"];
        if (!CryptographicOperations.FixedTimeEquals(HashPin(pin, salt), savedHash))
        {
            throw new UnauthorizedAccessException("The manager PIN is incorrect.");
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

    private static string CreateReceiptNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string businessDate)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM Sales WHERE BusinessDate = $businessDate;";
        command.Parameters.AddWithValue("$businessDate", businessDate);
        var sequence = checked(Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) + 1);
        var date = DateTime.ParseExact(
            businessDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None);
        return $"{date:yyyyMMdd}-{sequence:0000}";
    }

    private static byte[] HashPin(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, PinIterations, HashAlgorithmName.SHA256, PinHashSize);

    private static void ValidateDisplayName(string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (displayName.Trim().Length > 80)
        {
            throw new ArgumentOutOfRangeException(nameof(displayName), "Names cannot exceed 80 characters.");
        }
    }

    private static void ValidatePin(string pin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pin);
        if (pin.Length is < 4 or > 8 || pin.Any(character => !char.IsAsciiDigit(character)))
        {
            throw new ArgumentException("A PIN must contain 4 to 8 digits.", nameof(pin));
        }
    }

    private static string FormatRole(PosUserRole role) => role switch
    {
        PosUserRole.Cashier => "cashier",
        PosUserRole.Manager => "manager",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static PosUserRole ParseRole(string role) => role switch
    {
        "cashier" => PosUserRole.Cashier,
        "manager" => PosUserRole.Manager,
        _ => throw new InvalidDataException($"Unknown user role '{role}'.")
    };

    private sealed record ProductData(
        Guid ProductId,
        string Name,
        long SellingPriceKes,
        int StockQuantity,
        bool TracksStock);

    private sealed record PreparedLine(ProductData Product, int Quantity, long DiscountKes);
}
