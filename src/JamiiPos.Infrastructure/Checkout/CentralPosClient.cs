using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class CentralPosClient :
    IPosStore,
    IProductCatalogStore,
    ISalesDocumentStore,
    IShopSettingsStore,
    IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly HttpClient _httpClient;
    private string? _accessToken;

    public CentralPosClient(Uri baseAddress)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (baseAddress.Scheme != Uri.UriSchemeHttps && !baseAddress.IsLoopback)
        {
            throw new ArgumentException("The POS server address must use HTTPS.", nameof(baseAddress));
        }

        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(
                baseAddress.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
                    ? baseAddress.AbsoluteUri
                    : $"{baseAddress.AbsoluteUri}/",
                UriKind.Absolute),
            Timeout = TimeSpan.FromSeconds(4)
        };
    }

    public Uri BaseAddress => _httpClient.BaseAddress!;
    public event EventHandler? SessionExpired;

    public bool CheckHealth()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "health");
        using var response = Send(request, authenticated: false);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "health");
        using var response = await SendAsync(request, authenticated: false, cancellationToken)
            .ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public void Logout()
    {
        if (_accessToken is null)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/session/logout");
            Send(request, authenticated: true);
        }
        finally
        {
            _accessToken = null;
        }
    }

    public bool HasUsers() =>
        SendJson<ServerSetupStatus>(HttpMethod.Get, "api/session/status", authenticated: false).HasUsers;

    public long GetManagerDiscountThresholdKes() =>
        SendJson<DiscountThresholdResponse>(
            HttpMethod.Get,
            "api/terminal/discount-threshold").ThresholdKes;

    public PosUser CreateInitialManager(string displayName, string pin) =>
        throw new NotSupportedException("Set up the first manager on the server computer.");

    public PosUser CreateUser(Guid managerUserId, string displayName, string pin, PosUserRole role) =>
        throw new NotSupportedException("Manage user accounts on the server computer.");

    public PosUser? Authenticate(string displayName, string pin)
    {
        try
        {
            var session = SendJson<LoginSessionResponse>(
                HttpMethod.Post,
                "api/session/login",
                new LoginRequest(displayName, pin),
                authenticated: false);
            _accessToken = session.AccessToken;
            return session.User;
        }
        catch (PosApiResponseException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }
    }

    public PosUser? VerifyCredentials(string displayName, string pin)
    {
        try
        {
            return SendJson<PosUser>(
                HttpMethod.Post,
                "api/session/verify-manager",
                new LoginRequest(displayName, pin));
        }
        catch (PosApiResponseException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }
    }

    public IReadOnlyList<ProductLookupResult> SearchProducts(string query, int limit = 30)
    {
        var path = $"api/products/search?query={Uri.EscapeDataString(query)}&limit={limit}";
        return SendJson<List<ProductLookupResult>>(HttpMethod.Get, path);
    }

    public ReceiptSnapshot? FindReceipt(string receiptNumber)
    {
        var path = $"api/receipts/{Uri.EscapeDataString(receiptNumber)}";
        try
        {
            return SendJson<ReceiptSnapshot>(HttpMethod.Get, path);
        }
        catch (PosApiResponseException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public CompletedSale CompleteCashSale(CashSaleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendJson<CompletedSale>(
            HttpMethod.Post,
            "api/sales",
            request.RequestId is null
                ? request with { RequestId = Guid.NewGuid() }
                : request);
    }

    public int GetStockQuantity(Guid productId) =>
        SendJson<StockQuantityResponse>(
            HttpMethod.Get,
            $"api/products/{productId:D}/stock").Quantity;

    public IReadOnlyList<CatalogProduct> FindProducts(string? query = null, int limit = 250)
    {
        var path = $"api/products?limit={limit}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += $"&query={Uri.EscapeDataString(query)}";
        }

        return SendJson<List<CatalogProduct>>(HttpMethod.Get, path);
    }

    public IReadOnlyList<CatalogProduct> FindLowStockProducts(int limit = 1000) =>
        throw new NotSupportedException("Stock management is available on the server computer.");

    public CatalogProduct SaveProduct(SaveProductRequest request) =>
        throw new NotSupportedException("Product management is available on the server computer.");

    public SalesDocumentSnapshot Create(CreateSalesDocumentRequest request) =>
        SendJson<SalesDocumentSnapshot>(HttpMethod.Post, "api/documents", request);

    public IReadOnlyList<CustomerRecord> FindCustomers(string? query = null, int limit = 1000)
    {
        var path = $"api/customers?limit={limit}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            path += $"&query={Uri.EscapeDataString(query)}";
        }

        return SendJson<List<CustomerRecord>>(HttpMethod.Get, path);
    }

    public IReadOnlyList<SalesDocumentSnapshot> FindDocuments(
        string? query = null,
        SalesDocumentType? type = null,
        int limit = 500)
    {
        var parameters = new List<string> { $"limit={limit}" };
        if (!string.IsNullOrWhiteSpace(query))
        {
            parameters.Add($"query={Uri.EscapeDataString(query)}");
        }

        if (type is not null)
        {
            parameters.Add($"type={Uri.EscapeDataString(type.Value.ToString())}");
        }

        return SendJson<List<SalesDocumentSnapshot>>(
            HttpMethod.Get,
            $"api/documents?{string.Join("&", parameters)}");
    }

    public SalesDocumentSnapshot? GetDocument(Guid documentId)
    {
        try
        {
            return SendJson<SalesDocumentSnapshot>(HttpMethod.Get, $"api/documents/{documentId:D}");
        }
        catch (PosApiResponseException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public SalesDocumentSnapshot RecordPayment(RecordInvoicePaymentRequest request) =>
        SendJson<SalesDocumentSnapshot>(
            HttpMethod.Post,
            $"api/documents/{request.DocumentId:D}/payments",
            request);

    public ShopSettings GetSettings() =>
        SendJson<ShopSettings>(HttpMethod.Get, "api/shop-settings");

    public void SaveSettings(Guid managerUserId, ShopSettings settings) =>
        throw new NotSupportedException("Shop settings are managed on the server computer.");

    public void Dispose() => _httpClient.Dispose();

    private TResponse SendJson<TResponse>(
        HttpMethod method,
        string path,
        object? body = null,
        bool authenticated = true)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        using var response = Send(request, authenticated);
        var payload = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
        {
            if (authenticated
                && response.StatusCode == HttpStatusCode.Unauthorized
                && request.RequestUri?.AbsolutePath != "/api/session/verify-manager")
            {
                _accessToken = null;
                SessionExpired?.Invoke(this, EventArgs.Empty);
                throw new InvalidOperationException(
                    "Your server session ended. Sign in again to continue.");
            }

            ThrowResponseException(response.StatusCode, payload);
        }

        return JsonSerializer.Deserialize<TResponse>(payload, JsonOptions)
            ?? throw new InvalidDataException("The POS server returned an empty response.");
    }

    private HttpResponseMessage Send(HttpRequestMessage request, bool authenticated)
    {
        if (authenticated)
        {
            if (_accessToken is null)
            {
                throw new UnauthorizedAccessException("Sign in to the till before continuing.");
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }

        try
        {
            return _httpClient.Send(request, HttpCompletionOption.ResponseHeadersRead);
        }
        catch (HttpRequestException exception)
        {
            throw new CentralServerUnavailableException(
                "Cannot reach the POS server. Check that the server computer and shop network are available.",
                exception);
        }
        catch (TaskCanceledException exception)
        {
            throw new CentralServerUnavailableException(
                "The POS server did not respond in time. Sales are paused until the connection returns.",
                exception);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        bool authenticated,
        CancellationToken cancellationToken)
    {
        if (authenticated && _accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }

        try
        {
            return await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new CentralServerUnavailableException(
                "Cannot reach the POS server. Check that the server computer and shop network are available.",
                exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CentralServerUnavailableException(
                "The POS server did not respond in time. Sales are paused until the connection returns.",
                exception);
        }
    }

    private static void ThrowResponseException(HttpStatusCode statusCode, string payload)
    {
        var detail = "The POS server could not complete the request.";
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("detail", out var detailElement)
                && detailElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(detailElement.GetString()))
            {
                detail = detailElement.GetString()!;
            }
        }
        catch (JsonException)
        {
        }

        switch (statusCode)
        {
            case HttpStatusCode.BadRequest:
                throw new ArgumentException(detail);
            case HttpStatusCode.Unauthorized:
                throw new PosApiResponseException(statusCode, detail);
            case HttpStatusCode.Forbidden:
                throw new UnauthorizedAccessException(detail);
            case HttpStatusCode.NotFound:
                throw new PosApiResponseException(statusCode, detail);
            case HttpStatusCode.Conflict:
                throw new InvalidOperationException(detail);
            default:
                throw new PosApiResponseException(statusCode, detail);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed record ServerSetupStatus(bool HasUsers);
    private sealed record DiscountThresholdResponse(long ThresholdKes);
    private sealed record StockQuantityResponse(int Quantity);
    private sealed record LoginRequest(string DisplayName, string Pin);
    private sealed record LoginSessionResponse(PosUser User, string AccessToken);
}

public sealed class CentralServerUnavailableException : InvalidOperationException
{
    public CentralServerUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class PosApiResponseException : Exception
{
    public PosApiResponseException(HttpStatusCode statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode StatusCode { get; }
}
