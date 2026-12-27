using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EcommerceApi.Authorization;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace EcommerceApi.Tests;

public sealed class McpToolsTests : IClassFixture<ApiFactory>
{
    private static readonly int[] OneProductId = [1];
    private static readonly int[] TwoProductIds = [1, 2];

    private readonly ApiFactory _factory;

    public McpToolsTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static HttpClientTransport CreateTransport(HttpClient httpClient) =>
        new(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(httpClient.BaseAddress!, "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false
            },
            httpClient,
            loggerFactory: null,
            ownsHttpClient: false);

    private const string OrderWriteScopes = ApiScopes.OrdersWrite;
    private const string McpScopes = ApiScopes.McpRead;

    private HttpClient CreateClient(string? user, string? scopes = null)
    {
        var client = _factory.CreateClient();
        if (user is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user);
        }

        if (scopes is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scopes);
        }

        return client;
    }

    private static string ReadText(CallToolResult result) =>
        string.Join(
            "\n",
            result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    [Fact]
    public async Task McpTools_ListProductsAndOrderForAuthenticatedCaller()
    {
        var user = $"mcp-{Guid.NewGuid():N}";
        using var orderClient = CreateClient(user, OrderWriteScopes);
        using var createResponse = await orderClient.PostAsJsonAsync(
            "/api/orders",
            new { productIds = TwoProductIds });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        using var httpClient = CreateClient(user, McpScopes);
        using var payload = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var orderId = payload.RootElement.GetProperty("id").GetInt32();

        await using var client = await McpClient.CreateAsync(CreateTransport(httpClient));

        var tools = await client.ListToolsAsync();
        Assert.Contains(tools, tool => tool.Name == "listar_productos");
        Assert.Contains(tools, tool => tool.Name == "consultar_pedido");

        var products = await client.CallToolAsync(
            "listar_productos",
            new Dictionary<string, object?>());
        Assert.True(products.IsError is not true);
        Assert.Contains("Laptop", ReadText(products));

        var order = await client.CallToolAsync(
            "consultar_pedido",
            new Dictionary<string, object?> { ["id"] = orderId });
        Assert.True(order.IsError is not true);

        using var orderPayload = JsonDocument.Parse(ReadText(order));
        var orderRoot = orderPayload.RootElement;
        Assert.True(GetProperty(orderRoot, "encontrado").GetBoolean());
        Assert.Equal(orderId, GetProperty(orderRoot, "id").GetInt32());
    }

    [Fact]
    public async Task McpTools_ConsultarPedido_DoesNotRevealAnotherUsersOrder()
    {
        var owner = $"mcp-owner-{Guid.NewGuid():N}";
        var other = $"mcp-other-{Guid.NewGuid():N}";
        using var ownerOrderClient = CreateClient(owner, OrderWriteScopes);
        using var otherOrderClient = CreateClient(other, OrderWriteScopes);

        using var createResponse = await ownerOrderClient.PostAsJsonAsync(
            "/api/orders",
            new { productIds = OneProductId });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        using var created = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var orderId = created.RootElement.GetProperty("id").GetInt32();

        using var otherClient = CreateClient(other, McpScopes);
        await using var client = await McpClient.CreateAsync(CreateTransport(otherClient));
        var order = await client.CallToolAsync(
            "consultar_pedido",
            new Dictionary<string, object?> { ["id"] = orderId });

        Assert.True(order.IsError is not true);

        using var payload = JsonDocument.Parse(ReadText(order));
        var root = payload.RootElement;

        Assert.False(GetProperty(root, "encontrado").GetBoolean());
        Assert.DoesNotContain(
            root.EnumerateObject(),
            property => string.Equals(property.Name, "id", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Mcp_GetWithToken_IsNotMappedInStatelessMode()
    {
        using var httpClient = CreateClient($"mcp-get-{Guid.NewGuid():N}", McpScopes);

        var response = await httpClient.GetAsync("/mcp");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task McpTools_WithoutToken_ReturnUnauthorized()
    {
        using var httpClient = CreateClient(user: null);

        var response = await httpClient.PostAsync(
            "/mcp",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task McpClient_WithoutToken_CannotConnect()
    {
        using var httpClient = CreateClient(user: null);
        var transport = CreateTransport(httpClient);

        await Assert.ThrowsAnyAsync<Exception>(async () => await McpClient.CreateAsync(transport));
    }

    [Fact]
    public async Task Mcp_WithoutMcpReadScope_ReturnsForbidden()
    {
        using var httpClient = CreateClient($"mcp-no-scope-{Guid.NewGuid():N}");

        var response = await httpClient.PostAsync(
            "/mcp",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// The SDK may serialize tool results with PascalCase or camelCase depending
    /// on its defaults; the assertion is about the value, not the casing.
    /// </summary>
    private static JsonElement GetProperty(JsonElement element, string name) =>
        element.EnumerateObject()
            .First(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            .Value;
}
