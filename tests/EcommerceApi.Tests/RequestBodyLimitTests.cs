using System.Net;
using System.Text;
using System.Text.Json;
using EcommerceApi.Authorization;
using Xunit;

namespace EcommerceApi.Tests;

/// <summary>
/// Real Kestrel pipeline check for the 16 KB write limit. TestServer does not
/// enforce [RequestSizeLimit], so these tests opt into Kestrel.
/// </summary>
public sealed class RequestBodyLimitTests
{
    private const int LimitBytes = 16 * 1024;
    private const int OverLimitBytes = 17 * 1024;

    private static string OrderBodyOfSize(int bytes)
    {
        const string json = "{\"productIds\":[1]}";
        Assert.True(json.Length <= bytes);
        return json + new string(' ', bytes - json.Length);
    }

    [Fact]
    public async Task CreateOrder_At16Kb_ReturnsCreated()
    {
        using var factory = new ApiFactory(useKestrel: true);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, $"body-limit-owner-{Guid.NewGuid():N}");
        client.DefaultRequestHeaders.Add(
            TestAuthHandler.ScopeHeader,
            ApiScopes.OrdersRead + " " + ApiScopes.OrdersWrite);

        var body = OrderBodyOfSize(LimitBytes);
        Assert.Equal(LimitBytes, Encoding.UTF8.GetByteCount(body));

        var response = await client.PostAsync(
            "/api/orders",
            new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CreateOrder_Over16Kb_ReturnsPayloadTooLarge()
    {
        using var factory = new ApiFactory(useKestrel: true);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, $"body-limit-over-{Guid.NewGuid():N}");
        client.DefaultRequestHeaders.Add(
            TestAuthHandler.ScopeHeader,
            ApiScopes.OrdersRead + " " + ApiScopes.OrdersWrite);

        var body = OrderBodyOfSize(OverLimitBytes);
        Assert.Equal(OverLimitBytes, Encoding.UTF8.GetByteCount(body));

        var response = await client.PostAsync(
            "/api/orders",
            new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(413, payload.RootElement.GetProperty("status").GetInt32());
        var text = payload.RootElement.GetRawText();
        Assert.DoesNotContain("internal", text, StringComparison.OrdinalIgnoreCase);
    }
}
