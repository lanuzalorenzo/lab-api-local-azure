using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EcommerceApi.Authorization;
using LL.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace EcommerceApi.Tests;

/// <summary>
/// Exercises the real JwtBearer pipeline composed in Program.cs. The API pins
/// RS256 and validates signature, issuer, audience and lifetime; the tests sign
/// RS256 tokens locally with a generated RSA key and inject only the public key,
/// so no tenant, JWKS download or network access is involved.
/// </summary>
public sealed class JwtBearerTests
{
    private static readonly int[] OneProductId = [1];

    private const string Audience = "api://11111111-1111-1111-1111-111111111111";
    private const string Issuer =
        "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0";
    private const string OtherTenantIssuer =
        "https://login.microsoftonline.com/22222222-2222-2222-2222-222222222222/v2.0";

    [Fact]
    public async Task GetProducts_WithoutToken_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithMalformedToken_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "not-a-jwt");

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTokenSignedByAnotherKey_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var intruder = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            intruder.CreateToken(scopes: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTokenFromAnotherTenant_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(
                issuer: OtherTenantIssuer,
                scopes: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTokenForAnotherAudience_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(
                audience: "api://other",
                scopes: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithExpiredToken_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(
                lifetime: TimeSpan.FromMinutes(-5),
                scopes: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithAlgNoneToken_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateUnsignedToken("none-user", scopes: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithHs256Token_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        var localIssuer = new LocalJwtIssuer(Audience);
        var token = localIssuer.CreateToken(
            subject: "hs256-user",
            lifetime: TimeSpan.FromMinutes(5),
            issuer: Issuer,
            audience: Audience);
        using var client = CreateClient(factory, token);

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTamperedAlgHeader_ReturnsUnauthorized()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        var validToken = issuer.CreateToken(scopes: [ApiScopes.CatalogRead]);
        var tampered = TestRsaJwtIssuer.ReplaceHeaderAlgorithm(
            validToken,
            SecurityAlgorithms.HmacSha256);
        using var client = CreateClient(factory, tampered);

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void ApiOptions_AllowOnlyRs256AndKeepValidationEnabled()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = factory.CreateClient();

        var options = factory.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);

        Assert.NotNull(options);
        Assert.Equal(Audience, options.Audience);
        Assert.Equal(Issuer, options.TokenValidationParameters.ValidIssuer);
        Assert.Equal(Audience, options.TokenValidationParameters.ValidAudience);
        Assert.Equal(
            [SecurityAlgorithms.RsaSha256],
            options.TokenValidationParameters.ValidAlgorithms);
        Assert.True(options.TokenValidationParameters.RequireSignedTokens);
        Assert.True(options.TokenValidationParameters.ValidateIssuerSigningKey);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.True(options.TokenValidationParameters.ValidateLifetime);
    }

    [Fact]
    public void Production_IgnoresTestingJwtKeyOverride()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new ProductionJwtApiFactory(issuer.PublicKeyPem);

        var options = factory.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);

        Assert.Equal(Issuer, options.Authority);
        Assert.NotEmpty(options.MetadataAddress);
        Assert.True(options.RequireHttpsMetadata);
        Assert.NotNull(options.ConfigurationManager);
        Assert.Null(options.TokenValidationParameters.IssuerSigningKey);
    }

    [Fact]
    public async Task GetProducts_WithValidTokenWithoutScope_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, issuer.CreateToken());

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithCatalogReadScope_ReturnsOk()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithCatalogReadRole_ReturnsOk()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(roles: [ApiScopes.CatalogRead]));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithValidTokenWithoutRole_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, issuer.CreateToken());

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Missing role",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithDifferentRoleClaim_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(roles: ["orders.write"]));

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Wrong role",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithCatalogWriteScope_ReturnsCreated()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.CatalogWrite]));

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Allowed scope",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithCatalogReadScopeOnly_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.CatalogRead]));

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Read scope only",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithRoleClaim_ReturnsCreated()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(roles: [CatalogRoles.Write]));

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Allowed role",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CreateOrder_WithoutOrdersWriteScope_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.OrdersRead]));

        var response = await client.PostAsJsonAsync(
            "/api/orders",
            new { productIds = OneProductId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateOrder_WithOrdersWriteScope_ReturnsCreated()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.OrdersWrite]));

        var response = await client.PostAsJsonAsync(
            "/api/orders",
            new { productIds = OneProductId });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task GetOrders_WithoutOrdersReadScope_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.OrdersWrite]));

        var response = await client.GetAsync("/api/orders");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetOrders_WithOrdersReadScope_ReturnsOk()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.OrdersRead]));

        var response = await client.GetAsync("/api/orders");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetOrderEvents_WithoutOrdersReadScope_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        var token = issuer.CreateToken(
            subject: "sse-scope-user",
            scopes: [ApiScopes.OrdersWrite]);
        using var client = CreateClient(factory, token);

        var createResponse = await client.PostAsJsonAsync(
            "/api/orders",
            new { productIds = OneProductId });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var payload = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var orderId = payload.RootElement.GetProperty("id").GetInt32();

        var response = await client.GetAsync($"/api/pedidos/{orderId}/eventos");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetOrderEvents_WithOrdersReadScope_ReturnsOk()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var writer = CreateClient(
            factory,
            issuer.CreateToken(
                subject: "sse-read-user",
                scopes: [ApiScopes.OrdersWrite]));
        using var reader = CreateClient(
            factory,
            issuer.CreateToken(
                subject: "sse-read-user",
                scopes: [ApiScopes.OrdersRead]));

        var createResponse = await writer.PostAsJsonAsync(
            "/api/orders",
            new { productIds = OneProductId });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var payload = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var orderId = payload.RootElement.GetProperty("id").GetInt32();

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await reader.GetAsync(
            $"/api/pedidos/{orderId}/eventos",
            HttpCompletionOption.ResponseHeadersRead,
            cancellation.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Mcp_WithoutMcpReadScope_ReturnsForbidden()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.OrdersRead]));

        using var content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/mcp", content);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Mcp_WithMcpReadScope_ReturnsOk()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateToken(scopes: [ApiScopes.McpRead]));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");

        using var content = new StringContent(
            """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}
            """,
            System.Text.Encoding.UTF8,
            "application/json");
        var response = await client.PostAsync("/mcp", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Orders_WithValidTokens_IsolateUsersBySubject()
    {
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        string[] scopes = [ApiScopes.OrdersRead, ApiScopes.OrdersWrite];
        using var ownerClient = CreateClient(
            factory,
            issuer.CreateToken(subject: "jwt-owner", scopes: scopes));
        using var otherClient = CreateClient(
            factory,
            issuer.CreateToken(subject: "jwt-other", scopes: scopes));

        var createResponse = await ownerClient.PostAsJsonAsync(
            "/api/orders",
            new { productIds = OneProductId });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        using var payload = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var orderId = payload.RootElement.GetProperty("id").GetInt32();

        var ownerRead = await ownerClient.GetAsync($"/api/orders/{orderId}");
        var otherRead = await otherClient.GetAsync($"/api/orders/{orderId}");

        Assert.Equal(HttpStatusCode.OK, ownerRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherRead.StatusCode);
    }

    private static HttpClient CreateClient(JwtApiFactory factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

internal sealed class JwtApiFactory : WebApplicationFactory<Program>
{
    private readonly TestRsaJwtIssuer _issuer;
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"ecommerce-api-jwt-tests-{Guid.NewGuid():N}.db");

    public JwtApiFactory(TestRsaJwtIssuer issuer)
    {
        _issuer = issuer;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("AzureAd:TenantId", "00000000-0000-0000-0000-000000000000");
        builder.UseSetting("AzureAd:ClientId", "11111111-1111-1111-1111-111111111111");
        builder.UseSetting("AzureAd:Audience", _issuer.Audience);
        builder.UseSetting("AzureAd:Authority", _issuer.Issuer);

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AzureAd:TenantId"] = "00000000-0000-0000-0000-000000000000",
                ["AzureAd:ClientId"] = "11111111-1111-1111-1111-111111111111",
                ["AzureAd:Audience"] = "api://11111111-1111-1111-1111-111111111111",
                ["AzureAd:Authority"] = "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0",
                ["Cors:AllowedOrigins:0"] = "https://frontend.test",
                ["Storage:ConnectionString"] = $"Data Source={_databasePath};Pooling=False",
                ["Publisher:Mode"] = "Log",
                ["OrderEvents:HeartbeatInterval"] = "00:00:02",
                ["TestingJwt:PublicKeyPem"] = _issuer.PublicKeyPem
            });
        });
        builder.UseSetting("TestingJwt:PublicKeyPem", _issuer.PublicKeyPem);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = _databasePath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}

internal sealed class ProductionJwtApiFactory : WebApplicationFactory<Program>
{
    private readonly string _publicKeyPem;
    private readonly string _databasePath =
        Path.Combine(
            Path.GetTempPath(),
            $"ecommerce-api-production-tests-{Guid.NewGuid():N}.db");

    public ProductionJwtApiFactory(string publicKeyPem)
    {
        _publicKeyPem = publicKeyPem;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("AzureAd:TenantId", "00000000-0000-0000-0000-000000000000");
        builder.UseSetting("AzureAd:ClientId", "11111111-1111-1111-1111-111111111111");
        builder.UseSetting("AzureAd:Audience", "api://11111111-1111-1111-1111-111111111111");
        builder.UseSetting("AzureAd:Authority", "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0");
        builder.UseSetting("TestingJwt:PublicKeyPem", _publicKeyPem);
        builder.UseSetting("Storage:ConnectionString", $"Data Source={_databasePath};Pooling=False");
        builder.UseSetting("Publisher:Mode", "Log");
        builder.UseSetting("OrderEvents:HeartbeatInterval", "00:00:02");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = _databasePath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
