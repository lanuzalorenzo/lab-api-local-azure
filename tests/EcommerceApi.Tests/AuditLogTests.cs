using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using EcommerceApi.Application.Products;
using EcommerceApi.Authorization;
using EcommerceApi.Domain.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace EcommerceApi.Tests;

/// <summary>
/// Audit lines must be parseable, carry the stable identity and the outcome
/// status, and never leak query strings, headers, bodies or tokens.
/// </summary>
public sealed class AuditLogTests
{
    private const string Issuer =
        "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0";
    private const string Audience = "api://11111111-1111-1111-1111-111111111111";
    private const string AuditCategory = "EcommerceApi.Logging.AuditLogMiddleware";

    private static readonly Regex AuditLine = new(
        "^AUDIT method=(?<method>\\S+) path=(?<path>\\S+) status=(?<status>\\d{3}) " +
        "user=(?<user>\\S+) traceId=(?<traceId>\\S+)$",
        RegexOptions.CultureInvariant);

    [Fact]
    public async Task AuthenticatedRequest_LogsAuditLineWithoutQueryHeadersOrBody()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user-a");
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, ApiScopes.CatalogRead);
        client.DefaultRequestHeaders.Add("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");
        client.DefaultRequestHeaders.Add("X-Secret-Header", "header-secret");

        var response = await client.GetAsync("/api/products?token=query-secret");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        Assert.Equal(LogLevel.Information, record.Level);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("GET", match.Groups["method"].Value);
        Assert.Equal("/api/products", match.Groups["path"].Value);
        Assert.Equal("200", match.Groups["status"].Value);
        Assert.Equal("user-a", match.Groups["user"].Value);
        Assert.Equal("0af7651916cd43dd8448eb211c80319c", match.Groups["traceId"].Value);
        Assert.DoesNotContain("query-secret", record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("header-secret", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnauthenticatedRequest_LogsAnonymousUserAndUnauthorizedStatus()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        using var client = host.CreateClient();

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("401", match.Groups["status"].Value);
        Assert.Equal("anonimo", match.Groups["user"].Value);
    }

    [Fact]
    public async Task ForbiddenRequest_LogsAuthenticatedUserAndForbiddenStatus()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user-b");
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, ApiScopes.CatalogRead);
        using var body = new StringContent(
            "{\"name\":\"body-secret\",\"price\":10,\"stock\":1}",
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/products", body);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("POST", match.Groups["method"].Value);
        Assert.Equal("/api/products", match.Groups["path"].Value);
        Assert.Equal("403", match.Groups["status"].Value);
        Assert.Equal("user-b", match.Groups["user"].Value);
        Assert.DoesNotContain("body-secret", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task JwtBearerRequest_LogsIdentityFromValidatedToken()
    {
        var recorder = new RecordingLoggerProvider();
        using var issuer = new TestRsaJwtIssuer(Issuer, Audience);
        using var factory = new JwtApiFactory(issuer);
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        var token = issuer.CreateToken(
            subject: "jwt-audit-user",
            scopes: [ApiScopes.CatalogRead]);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("200", match.Groups["status"].Value);
        Assert.Equal("jwt-audit-user", match.Groups["user"].Value);
        Assert.DoesNotContain(token, record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJ", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IdentityWithWhitespace_IsSanitizedInAuditLine()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user with space");
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, ApiScopes.CatalogRead);

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("user_with_space", match.Groups["user"].Value);
    }

    [Fact]
    public async Task AuthenticatedWithoutStableIdentifier_LogsDesconocido()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user-without-id");
        client.DefaultRequestHeaders.Add(TestAuthHandler.NoStableIdHeader, "true");
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, ApiScopes.CatalogRead);

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("desconocido", match.Groups["user"].Value);
    }

    [Fact]
    public async Task LongIdentityWithControlCharacter_IsSanitizedAndTruncatedTo128()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(recorder));
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            TestAuthHandler.UserHeader,
            "\t" + new string('u', 200));
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, ApiScopes.CatalogRead);

        var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        var user = match.Groups["user"].Value;
        Assert.Equal(128, user.Length);
        Assert.Equal("_" + new string('u', 127), user);
    }

    [Fact]
    public async Task HandledDomainException_LogsFinalBadRequestStatus()
    {
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(recorder);
                services.AddScoped<ICreateProductHandler, ThrowingCreateProductHandler>();
            });
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user-domain");
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, ApiScopes.CatalogWrite);
        using var body = new StringContent(
            "{\"name\":\"valid\",\"price\":10,\"stock\":1}",
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/products", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("400", match.Groups["status"].Value);
        Assert.Equal("user-domain", match.Groups["user"].Value);
    }

    [Fact]
    public async Task OversizedBody_LogsFinalPayloadTooLargeStatus()
    {
        const string json = "{\"productIds\":[1]}";
        var recorder = new RecordingLoggerProvider();
        using var factory = new ApiFactory(
            useKestrel: true,
            configureServices: services => services.AddSingleton<ILoggerProvider>(recorder));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user-oversized");
        client.DefaultRequestHeaders.Add(
            TestAuthHandler.ScopeHeader,
            ApiScopes.OrdersRead + " " + ApiScopes.OrdersWrite);
        var body = json + new string(' ', 17 * 1024 - json.Length);

        var response = await client.PostAsync(
            "/api/orders",
            new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var record = await WaitForSingleAuditRecordAsync(recorder);
        var match = AuditLine.Match(record.Message);
        Assert.True(match.Success, $"Unexpected audit line: {record.Message}");
        Assert.Equal("413", match.Groups["status"].Value);
        Assert.Equal("user-oversized", match.Groups["user"].Value);
    }

    private static async Task<LogRecord> WaitForSingleAuditRecordAsync(RecordingLoggerProvider recorder)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (true)
        {
            var records = recorder.Records
                .Where(entry => entry.Category == AuditCategory)
                .ToArray();
            if (records.Length == 1 || records.Length > 1 || DateTime.UtcNow >= deadline)
            {
                return Assert.Single(recorder.Records, entry => entry.Category == AuditCategory);
            }

            await Task.Delay(10);
        }
    }

    private sealed class ThrowingCreateProductHandler : ICreateProductHandler
    {
        public Task<ProductView> HandleAsync(
            CreateProductCommand command,
            CancellationToken cancellationToken = default) =>
            throw new DomainException("invalid domain state");
    }
}
