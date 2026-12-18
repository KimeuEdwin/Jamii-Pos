using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Server.Contracts;
using JamiiPos.Server.Security;
using JamiiPos.Server.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace JamiiPos.Server.Endpoints;

public static class TerminalEndpoints
{
    public static void MapTerminalEndpoints(this WebApplication app)
    {
        app.MapGet("/health", (ICentralPosService service) =>
                {
                    service.CheckDatabase();
                    return TypedResults.Ok(new HealthResponse("ok", DateTimeOffset.UtcNow));
                })
            .WithName("GetServerHealth")
            .WithSummary("Check that the central POS server is running")
            .WithDescription("Used by cashier terminals to confirm the central service is available.")
            .Produces<HealthResponse>();

        app.MapGet(
                "/api/session/status",
                (ICentralPosService service) =>
                    TypedResults.Ok(new SetupStatusResponse(service.HasUsers())))
            .WithName("GetTerminalSetupStatus")
            .WithSummary("Check whether cashier accounts have been configured")
            .Produces<SetupStatusResponse>();

        app.MapPost(
                "/api/session/login",
                Results<Ok<LoginSessionResponse>, UnauthorizedHttpResult, ProblemHttpResult>
                    (LoginRequest request, ICentralPosService service, PosSessionStore sessions) =>
                {
                    var user = service.Authenticate(request.DisplayName, request.Pin);
                    if (user is null)
                    {
                        return TypedResults.Unauthorized();
                    }

                    if (user.Role != PosUserRole.Cashier)
                    {
                        return TypedResults.Problem(
                            "Manager sign-in and administration are available on the server computer.",
                            statusCode: StatusCodes.Status403Forbidden);
                    }

                    var (token, cashier) = sessions.Create(user);
                    return TypedResults.Ok(new LoginSessionResponse(cashier, token));
                })
            .WithName("LoginCashier")
            .WithSummary("Sign a cashier in to a terminal")
            .WithDescription("Manager accounts are restricted to the server computer.")
            .Produces<LoginSessionResponse>()
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapPost(
                "/api/session/verify-manager",
                Results<Ok<PosUser>, UnauthorizedHttpResult>
                    (LoginRequest request, HttpContext context, ICentralPosService service) =>
                {
                    _ = GetCashier(context);
                    var user = service.VerifyCredentials(request.DisplayName, request.Pin);
                    return user?.Role == PosUserRole.Manager
                        ? TypedResults.Ok(user)
                        : TypedResults.Unauthorized();
                })
            .WithName("VerifyManagerApproval")
            .WithSummary("Verify a manager PIN for a cashier discount")
            .Produces<PosUser>()
            .Produces(StatusCodes.Status401Unauthorized);

        app.MapPost("/api/session/logout", (HttpContext context, PosSessionStore sessions) =>
            {
                if (context.Items["PosAccessToken"] is string token)
                {
                    sessions.Remove(token);
                }

                return TypedResults.NoContent();
            })
            .WithName("LogoutTerminal")
            .WithSummary("End the current cashier terminal session")
            .Produces(StatusCodes.Status204NoContent);

        app.MapGet(
                "/api/terminal/discount-threshold",
                (ICentralPosService service) =>
                    TypedResults.Ok(new DiscountThresholdResponse(service.GetManagerDiscountThresholdKes())))
            .WithName("GetDiscountThreshold")
            .WithSummary("Get the manager discount-approval threshold")
            .Produces<DiscountThresholdResponse>();

        app.MapGet(
                "/api/products",
                (string? query, int? limit, ICentralPosService service) =>
                    TypedResults.Ok(service.FindProducts(query, limit ?? 250)))
            .WithName("FindTerminalProducts")
            .WithSummary("Find active products for the cashier till")
            .Produces<IReadOnlyList<CatalogProduct>>();

        app.MapGet(
                "/api/products/search",
                (string query, int? limit, ICentralPosService service) =>
                    TypedResults.Ok(service.SearchProducts(query, limit ?? 30)))
            .WithName("SearchTerminalProducts")
            .WithSummary("Search products by name or barcode")
            .Produces<IReadOnlyList<ProductLookupResult>>();

        app.MapGet(
                "/api/products/{productId:guid}/stock",
                Results<Ok<StockQuantityResponse>, NotFound>
                    (Guid productId, ICentralPosService service) =>
                {
                    try
                    {
                        return TypedResults.Ok(new StockQuantityResponse(service.GetStockQuantity(productId)));
                    }
                    catch (KeyNotFoundException)
                    {
                        return TypedResults.NotFound();
                    }
                })
            .WithName("GetProductStock")
            .WithSummary("Get a product's current Main Store quantity")
            .Produces<StockQuantityResponse>()
            .Produces(StatusCodes.Status404NotFound);

        app.MapPost(
                "/api/sales",
                (CashSaleRequest request, HttpContext context, ICentralPosService service) =>
                {
                    var sale = service.CompleteCashSale(GetCashier(context), request);
                    return TypedResults.Created($"/api/sales/{sale.SaleId:D}", sale);
                })
            .WithName("CompleteCashSale")
            .WithSummary("Complete a cash sale and record its stock and payment changes")
            .Produces<CompletedSale>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet(
                "/api/receipts/{receiptNumber}",
                Results<Ok<ReceiptSnapshot>, NotFound>
                    (string receiptNumber, ICentralPosService service) =>
                {
                    var receipt = service.FindReceipt(receiptNumber);
                    return receipt is null
                        ? TypedResults.NotFound()
                        : TypedResults.Ok(receipt);
                })
            .WithName("GetReceipt")
            .WithSummary("Find a saved receipt for reprinting")
            .Produces<ReceiptSnapshot>()
            .Produces(StatusCodes.Status404NotFound);

        app.MapPost(
                "/api/documents",
                (CreateSalesDocumentRequest request, HttpContext context, ICentralPosService service) =>
                {
                    var document = service.CreateDocument(GetCashier(context), request);
                    return TypedResults.Created($"/api/documents/{document.DocumentId:D}", document);
                })
            .WithName("CreateSalesDocument")
            .WithSummary("Create a quotation, proforma invoice, or final invoice")
            .Produces<SalesDocumentSnapshot>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet(
                "/api/documents",
                (string? query, string? type, int? limit, ICentralPosService service) =>
                {
                    SalesDocumentType? documentType = null;
                    if (!string.IsNullOrWhiteSpace(type))
                    {
                        if (!Enum.TryParse(type, ignoreCase: true, out SalesDocumentType parsedType)
                            || !Enum.IsDefined(parsedType))
                        {
                            throw new ArgumentException("Choose a valid document type.", nameof(type));
                        }

                        documentType = parsedType;
                    }

                    return TypedResults.Ok(service.FindDocuments(query, documentType, limit ?? 500));
                })
            .WithName("FindSalesDocuments")
            .WithSummary("Search quotations, proforma invoices, and final invoices")
            .Produces<IReadOnlyList<SalesDocumentSnapshot>>();

        app.MapGet(
                "/api/customers",
                (string? query, int? limit, HttpContext context,
                    ICentralPosService service, CancellationToken cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _ = GetCashier(context);
                    var customers = service.FindCustomers(query, limit ?? 1000)
                        .Select(customer => new CustomerResponse(
                            customer.CustomerId,
                            customer.Name,
                            customer.Phone,
                            customer.Address,
                            customer.IsActive))
                        .ToArray();
                    return TypedResults.Ok(customers);
                })
            .WithName("FindTerminalCustomers")
            .WithSummary("Find active customers for an authenticated POS terminal")
            .WithDescription("Returns saved customer details so a cashier can reuse them when creating an invoice.")
            .Produces<IReadOnlyList<CustomerResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapGet(
                "/api/documents/{documentId:guid}",
                Results<Ok<SalesDocumentSnapshot>, NotFound>
                    (Guid documentId, ICentralPosService service) =>
                {
                    var document = service.GetDocument(documentId);
                    return document is null
                        ? TypedResults.NotFound()
                        : TypedResults.Ok(document);
                })
            .WithName("GetSalesDocument")
            .WithSummary("Get a saved sales document")
            .Produces<SalesDocumentSnapshot>()
            .Produces(StatusCodes.Status404NotFound);

        app.MapPost(
                "/api/documents/{documentId:guid}/payments",
                (Guid documentId, RecordInvoicePaymentRequest request,
                    HttpContext context, ICentralPosService service) =>
                {
                    var paymentRequest = request with { DocumentId = documentId };
                    return TypedResults.Ok(service.RecordPayment(GetCashier(context), paymentRequest));
                })
            .WithName("RecordInvoicePayment")
            .WithSummary("Record a payment against an issued invoice")
            .Produces<SalesDocumentSnapshot>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet(
                "/api/shop-settings",
                (ICentralPosService service) => TypedResults.Ok(service.GetShopSettings()))
            .WithName("GetShopSettings")
            .WithSummary("Get shop details needed to print receipts and documents")
            .Produces<ShopSettings>();
    }

    private static PosUser GetCashier(HttpContext context) =>
        context.Items[typeof(PosUser)] as PosUser
        ?? throw new UnauthorizedAccessException("Sign in to the till before continuing.");
}
