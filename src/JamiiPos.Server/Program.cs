using System.Text.Json.Serialization;
using JamiiPos.Infrastructure.Backup;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using JamiiPos.Server.Endpoints;
using JamiiPos.Server.Middleware;
using JamiiPos.Server.Security;
using JamiiPos.Server.Services;
using System.Security.Cryptography.X509Certificates;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<PosApiExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddWindowsService(options => options.ServiceName = "Jamii POS Central Server");

var databasePath = builder.Configuration["JAMII_POS_DATABASE_PATH"]
    ?? Environment.GetEnvironmentVariable("JAMII_POS_DATABASE_PATH");
if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(databasePath))
{
    throw new InvalidOperationException(
        "Set JAMII_POS_DATABASE_PATH to the single database file on the server computer.");
}

var database = string.IsNullOrWhiteSpace(databasePath)
    ? SqliteDatabase.CreateDefault()
    : new SqliteDatabase(databasePath);
database.Initialize(seedSampleProducts: builder.Environment.IsDevelopment());

builder.Services.AddSingleton(database);
builder.Services.AddSingleton<PosStore>();
builder.Services.AddSingleton<ProductCatalogStore>();
builder.Services.AddSingleton<SalesDocumentStore>();
builder.Services.AddSingleton<CustomerDirectoryStore>();
builder.Services.AddSingleton<ShopSettingsStore>();
builder.Services.AddSingleton<BackupStore>();
builder.Services.AddSingleton<PosSessionStore>();
builder.Services.AddSingleton<ICentralPosService, CentralPosService>();
builder.Services.AddHostedService<DailyBackupService>();

var certificatePath = builder.Configuration["JAMII_POS_TLS_CERTIFICATE_PATH"]
    ?? Environment.GetEnvironmentVariable("JAMII_POS_TLS_CERTIFICATE_PATH");
var certificatePassword = builder.Configuration["JAMII_POS_TLS_CERTIFICATE_PASSWORD"]
    ?? Environment.GetEnvironmentVariable("JAMII_POS_TLS_CERTIFICATE_PASSWORD");
var certificateThumbprint = builder.Configuration["JAMII_POS_TLS_CERTIFICATE_THUMBPRINT"]
    ?? Environment.GetEnvironmentVariable("JAMII_POS_TLS_CERTIFICATE_THUMBPRINT");
var httpsPort = int.TryParse(
        builder.Configuration["JAMII_POS_HTTPS_PORT"],
        out var configuredPort)
    ? configuredPort
    : 5443;

builder.WebHost.ConfigureKestrel(options =>
{
    if (!string.IsNullOrWhiteSpace(certificatePath))
    {
        options.ListenAnyIP(httpsPort, listen =>
            listen.UseHttps(certificatePath, certificatePassword));
    }
    else if (!string.IsNullOrWhiteSpace(certificateThumbprint))
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        var matches = store.Certificates.Find(
            X509FindType.FindByThumbprint,
            certificateThumbprint.Replace(" ", string.Empty, StringComparison.Ordinal),
            validOnly: true);
        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                "The configured POS TLS certificate was not found in the Local Machine personal certificate store.");
        }

        var certificate = matches[0];
        options.ListenAnyIP(httpsPort, listen => listen.UseHttps(certificate));
    }
    else if (builder.Environment.IsDevelopment())
    {
        options.ListenLocalhost(5080);
    }
    else
    {
        options.ListenLocalhost(5080);
    }
});

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseMiddleware<PosSessionMiddleware>();
app.MapTerminalEndpoints();
app.Run();

public partial class Program;
