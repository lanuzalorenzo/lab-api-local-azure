using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using EcommerceApi.Application.Abstractions;
using EcommerceApi.Application.OrderProcessing;
using EcommerceApi.Application.Orders;
using EcommerceApi.Application.Products;
using EcommerceApi.Authorization;
using EcommerceApi.Configuration;
using EcommerceApi.ErrorHandling;
using EcommerceApi.Events;
using EcommerceApi.Infrastructure.Outbox;
using EcommerceApi.Infrastructure.Persistence;
using EcommerceApi.Infrastructure.Processing;
using EcommerceApi.Logging;
using EcommerceApi.Mcp;
using LL.Hosting;
using LL.Observabilidad;
using LL.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Include the W3C trace and span identifiers in every log scope. The simple
// console formatter prints them when Logging:Console:FormatterOptions:IncludeScopes
// is enabled, so the traceId returned in a 500 can be matched with the server log.
builder.Logging.Configure(options =>
{
    options.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId;
});

// La instrumentación entra por el paquete compartido: fuente y medidor estables,
// un alcance por identificador y las transiciones del outbox sin la carga. La
// fuente lleva el nombre de la API para no mezclarse con la del consumidor de
// eventos en un collector común.
builder.Services.AddObservabilidad(opciones => opciones.NombreDeLaFuente = "EcommerceApi");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddApiProblemDetails();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.AddExceptionHandler<BadHttpRequestExceptionHandler>();

// Telemetry is opt-in: without a connection string the SDK is not registered,
// because the Azure Monitor exporter throws on startup when it is missing. The
// deployment sets APPLICATIONINSIGHTS_CONNECTION_STRING in infra/main.bicep.
var appInsightsConnectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(appInsightsConnectionString))
{
    builder.Services.AddApplicationInsightsTelemetry();
}
builder.Services.AddApiHealthChecks();

// Composition root: the host is the only place that knows about concrete adapters.
// Application and domain code depend only on the ports.
builder.Services.Configure<StorageOptions>(
    builder.Configuration.GetSection(StorageOptions.SectionName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<SqliteSchemaInitializer>();
builder.Services.AddScoped<SqliteSession>();
builder.Services.AddScoped<IUnitOfWork, SqliteUnitOfWork>();

builder.Services.AddScoped<IProductRepository, SqliteProductRepository>();
builder.Services.AddScoped<IOrderRepository, SqliteOrderRepository>();
builder.Services.AddScoped<IOrderReadModel, SqliteOrderReadModel>();
builder.Services.AddScoped<IProcessedMessageStore, SqliteProcessedMessageStore>();

builder.Services.AddScoped<SqliteOutboxStore>();
builder.Services.AddScoped<IOutboxWriter>(provider => provider.GetRequiredService<SqliteOutboxStore>());
builder.Services.AddScoped<IOutboxStore>(provider => provider.GetRequiredService<SqliteOutboxStore>());
builder.Services.AddScoped<OutboxPublisher>();
builder.Services.AddHostedService<OutboxDispatcher>();

// The local sink proves the outbox pipeline; Service Bus is opt-in and requires a
// real namespace (Publisher__Mode=ServiceBus plus ServiceBus__ConnectionString).
var publisherMode = builder.Configuration["Publisher:Mode"] ?? "Log";
if (string.Equals(publisherMode, "ServiceBus", StringComparison.OrdinalIgnoreCase))
{
    var serviceBusOptions = builder.Configuration
        .GetSection(ServiceBusOptions.SectionName)
        .Get<ServiceBusOptions>() ?? new ServiceBusOptions();
    builder.Services.AddSingleton(serviceBusOptions);
    builder.Services.AddSingleton<IEventPublisher, ServiceBusEventPublisher>();
}
else
{
    builder.Services.AddSingleton<IEventPublisher, LoggingEventPublisher>();
}

builder.Services.AddScoped<IGetProductsHandler, GetProductsHandler>();
builder.Services.AddScoped<IGetProductByIdHandler, GetProductByIdHandler>();
builder.Services.AddScoped<ICreateProductHandler, CreateProductHandler>();

builder.Services.AddOptions<OrderEventsOptions>()
    .Bind(builder.Configuration.GetSection(OrderEventsOptions.SectionName))
    .Validate(options => options.HeartbeatInterval > TimeSpan.Zero, "OrderEvents:HeartbeatInterval must be positive.")
    .ValidateOnStart();

builder.Services.AddScoped<ICreateOrderHandler, CreateOrderHandler>();
builder.Services.AddScoped<IGetOrdersHandler, GetOrdersHandler>();
builder.Services.AddScoped<IGetOrderByIdHandler, GetOrderByIdHandler>();
builder.Services.AddOrderProcessing();

// Shared controls live in the LL packages: deny-by-default CORS, hardened JWT,
// rate limiting, security headers, ProblemDetails, HTTPS/HSTS and health checks.
builder.Services.AddDenyByDefaultCors(builder.Configuration);
builder.Services.AddRemoteIpRateLimiting();
// LL.Security 0.4.0 sets the 429 and the global limiter but does not add a
// Retry-After header. Post-configure the limiter options to keep the empty body
// and write the fixed window's remaining time as delta-seconds.
builder.Services.PostConfigure<RateLimiterOptions>(options =>
{
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.StatusCode = options.RejectionStatusCode;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            var seconds = Math.Clamp((int)Math.Ceiling(retryAfter.TotalSeconds), 1, 60);
            context.HttpContext.Response.Headers.RetryAfter =
                seconds.ToString(CultureInfo.InvariantCulture);
        }

        return ValueTask.CompletedTask;
    };
});
builder.Services.AddHardenedJwtBearer(options =>
{
    var azureAdOptions = builder.Configuration
        .GetSection(AzureAdOptions.SectionName)
        .Get<AzureAdOptions>() ?? new AzureAdOptions();
    options.Authority = azureAdOptions.Authority;
    options.Audience = azureAdOptions.Audience;
});
// LL.Security 0.4.0 does not expose ValidAlgorithms on HardenedJwtBearerOptions;
// post-configure the named bearer options to pin the asymmetric algorithm, keep
// signature, issuer, audience and lifetime checks on, and reject alg:none/HS256.
builder.Services.PostConfigure<JwtBearerOptions>(
    JwtBearerDefaults.AuthenticationScheme,
    options =>
    {
        var validation = options.TokenValidationParameters;
        validation.ValidAlgorithms = [SecurityAlgorithms.RsaSha256];
        validation.RequireSignedTokens = true;
        validation.ValidateIssuerSigningKey = true;
        validation.ValidateIssuer = true;
        validation.ValidateAudience = true;
        validation.ValidateLifetime = true;
    });
// Testing-only key source for local integration tests and the authenticated
// DAST job: the host still uses the real JwtBearer pipeline (RS256 allowlist,
// signature, issuer, audience and lifetime checks) but verifies tokens with an
// ephemeral local RSA public key instead of downloading Entra ID JWKS.
if (builder.Environment.IsEnvironment("Testing"))
{
    var testingJwt = builder.Configuration
        .GetSection(TestingJwtOptions.SectionName)
        .Get<TestingJwtOptions>();
    if (!string.IsNullOrWhiteSpace(testingJwt?.PublicKeyPem))
    {
        builder.Services.PostConfigure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme,
            options =>
            {
                options.Authority = string.Empty;
                options.MetadataAddress = string.Empty;
                options.RequireHttpsMetadata = false;
                options.ConfigurationManager = null;
                var rsa = RSA.Create();
                rsa.ImportFromPem(testingJwt.PublicKeyPem);
                var signingKey = new RsaSecurityKey(rsa);
                var validation = options.TokenValidationParameters;
                validation.IssuerSigningKey = signingKey;
                validation.IssuerSigningKeys = [signingKey];
                validation.ValidateIssuerSigningKey = true;
            });
    }
}
// App roles from Entra ID travel in the "roles" claim, which the JWT bearer
// handler maps to ClaimTypes.Role. Permission policies read that claim type.
builder.Services.AddPermissionPolicies(options => options.ClaimType = ClaimTypes.Role);
// Scopes travel in the "scp" claim; the matching roles are accepted for
// app-only tokens. The endpoint matrix is applied with [Authorize(Policy = ...)].
builder.Services.AddApiScopePolicies();

// MCP exposes only the read tools in CatalogTools. Stateless mode keeps each
// HTTP request self-contained, which is what the container deployment needs.
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<CatalogTools>();

var app = builder.Build();

var azureAdOptions = app.Configuration
    .GetSection(AzureAdOptions.SectionName)
    .Get<AzureAdOptions>() ?? new AzureAdOptions();

if (!azureAdOptions.IsConfigured)
{
    LogAzureAdConValoresDeEjemplo(app.Logger);
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Headers first: the exception handler clears them when it writes a response, and
// the middleware re-applies them before the response starts. The policy denies
// everything: this API returns JSON, SSE or MCP streams and is not embedded.
// Cross-Origin-Resource-Policy keeps other origins from loading its responses.
var securityHeaders = new SecurityHeadersOptions
{
    Csp = ContentSecurityPolicy.DenyAll(),
};
securityHeaders.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
app.UseSecurityHeaders(securityHeaders);
app.UseApiProblemDetails();
app.UseApiTransportSecurity(app.Environment);
app.UseCors("ApiCors");
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<AuditLogMiddleware>();
app.UseAuthorization();

app.MapControllers();
app.MapApiHealthChecks();
app.MapMcp("/mcp").RequireAuthorization(ApiScopes.McpRead);

await app.Services.GetRequiredService<SqliteSchemaInitializer>().InitializeAsync();

app.Run();

// Exposed so integration tests can use WebApplicationFactory<Program>.
public partial class Program { }

partial class Program
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "AzureAd is using placeholder values. Configure a real tenant before validating tokens. See docs/entra-id.md.")]
    private static partial void LogAzureAdConValoresDeEjemplo(ILogger logger);
}
