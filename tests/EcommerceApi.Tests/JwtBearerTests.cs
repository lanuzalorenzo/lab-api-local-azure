using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EcommerceApi.Authorization;
using LL.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EcommerceApi.Tests;

/// <summary>
/// Exercises the real JwtBearer pipeline composed in Program.cs through
/// LL.Security's local issuer. It validates signature, issuer, audience and
/// lifetime without a tenant; it does not replace the Entra ID JWKS test.
/// </summary>
public sealed class JwtBearerTests
{
    private const string Audience = "api://11111111-1111-1111-1111-111111111111";

    [Fact]
    public async Task GetProducts_WithoutToken_ReturnsUnauthorized()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithMalformedToken_ReturnsUnauthorized()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "not-a-jwt");

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithValidToken_ReturnsOk()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, issuer.CreateToken());

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTokenSignedByAnotherKey_ReturnsUnauthorized()
    {
        var issuer = new LocalJwtIssuer(Audience);
        var intruder = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, intruder.CreateToken());

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTokenFromAnotherIssuer_ReturnsUnauthorized()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, issuer.CreateToken(issuer: "https://other.test/"));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithTokenForAnotherAudience_ReturnsUnauthorized()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, issuer.CreateToken(audience: "api://other"));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_WithExpiredToken_ReturnsUnauthorized()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(factory, issuer.CreateToken(lifetime: TimeSpan.FromMinutes(-5)));

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithValidTokenWithoutRole_ReturnsForbidden()
    {
        var issuer = new LocalJwtIssuer(Audience);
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
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateTokenWithPermissions(["orders.write"], claimType: "roles"));

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Wrong role",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithRoleClaim_ReturnsCreated()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var client = CreateClient(
            factory,
            issuer.CreateTokenWithPermissions([CatalogRoles.Write], claimType: "roles"));

        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Allowed role",
            price = 10,
            stock = 1
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Orders_WithValidTokens_IsolateUsersBySubject()
    {
        var issuer = new LocalJwtIssuer(Audience);
        using var factory = new JwtApiFactory(issuer);
        using var ownerClient = CreateClient(factory, issuer.CreateToken(subject: "jwt-owner"));
        using var otherClient = CreateClient(factory, issuer.CreateToken(subject: "jwt-other"));

        var createResponse = await ownerClient.PostAsJsonAsync(
            "/api/orders",
            new { productIds = new[] { 1 } });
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
    private readonly LocalJwtIssuer _issuer;
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"ecommerce-api-jwt-tests-{Guid.NewGuid():N}.db");

    public JwtApiFactory(LocalJwtIssuer issuer)
    {
        _issuer = issuer;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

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
                ["OrderEvents:HeartbeatInterval"] = "00:00:02"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            // Program registers AddHardenedJwtBearer. Replacing the authentication
            // setup before AddLocalJwtBearer avoids a duplicate Bearer scheme while
            // keeping the real JwtBearer handler and the API's authorization pipeline.
            var authenticationSetups = services
                .Where(descriptor => descriptor.ServiceType == typeof(IConfigureOptions<AuthenticationOptions>))
                .ToList();
            foreach (var descriptor in authenticationSetups)
            {
                services.Remove(descriptor);
            }

            services.AddLocalJwtBearer(_issuer);
        });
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
