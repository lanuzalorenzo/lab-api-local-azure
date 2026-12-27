using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using EcommerceApi.Authorization;
using Xunit;

namespace EcommerceApi.Tests;

public sealed class OrderEventsEndpointsTests : IClassFixture<ApiFactory>
{
    private static readonly int[] OneProductId = [1];

    private readonly ApiFactory _factory;

    public OrderEventsEndpointsTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private const string ReadScopes = ApiScopes.OrdersRead;
    private const string WriteScopes = ApiScopes.OrdersWrite;
    private const string ReadWriteScopes = ApiScopes.OrdersRead + " " + ApiScopes.OrdersWrite;

    private HttpClient CreateClient(string? user = null, string? scopes = null)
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

    private static async Task<int> CreateOrderAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/orders", new { productIds = OneProductId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task GetOrderEvents_StreamsSnapshotStatusAndHeartbeat()
    {
        using var client = CreateClient($"sse-{Guid.NewGuid():N}", ReadWriteScopes);
        var orderId = await CreateOrderAsync(client);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        using var response = await client.GetAsync(
            $"/api/pedidos/{orderId}/eventos",
            HttpCompletionOption.ResponseHeadersRead,
            cancellation.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellation.Token);
        await using var events = SseParser.Create(stream).EnumerateAsync(cancellation.Token).GetAsyncEnumerator();

        Assert.True(await events.MoveNextAsync());
        Assert.Equal(OrderEventFeedTestNames.Snapshot, events.Current.EventType);
        var snapshot = JsonDocument.Parse(events.Current.Data);
        Assert.Equal(orderId, snapshot.RootElement.GetProperty("pedidoId").GetInt32());

        Assert.True(await events.MoveNextAsync());
        Assert.Equal(OrderEventFeedTestNames.Status, events.Current.EventType);
        var status = JsonDocument.Parse(events.Current.Data);
        Assert.Equal("confirmado", status.RootElement.GetProperty("estado").GetString());

        Assert.True(await events.MoveNextAsync());
        Assert.Equal(OrderEventFeedTestNames.Heartbeat, events.Current.EventType);
    }

    [Fact]
    public async Task GetOrderEvents_StopsWhenCallerCancels()
    {
        using var client = CreateClient($"sse-cancel-{Guid.NewGuid():N}", ReadWriteScopes);
        var orderId = await CreateOrderAsync(client);
        using var cancellation = new CancellationTokenSource();

        using var response = await client.GetAsync(
            $"/api/pedidos/{orderId}/eventos",
            HttpCompletionOption.ResponseHeadersRead,
            cancellation.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellation.Token);
        var parser = SseParser.Create(stream);
        await using var events = parser.EnumerateAsync(cancellation.Token).GetAsyncEnumerator();

        Assert.True(await events.MoveNextAsync());
        Assert.Equal(OrderEventFeedTestNames.Snapshot, events.Current.EventType);

        cancellation.Cancel();

        // Cancelling the caller's token ends the enumeration. At most the
        // already-buffered status event may still be delivered; a heartbeat
        // would mean the stream ignored the cancellation.
        var extraEvents = 0;
        try
        {
            while (await events.MoveNextAsync())
            {
                extraEvents++;
                Assert.NotEqual(OrderEventFeedTestNames.Heartbeat, events.Current.EventType);
            }
        }
        catch (OperationCanceledException)
        {
            // The parser may surface the cancellation instead of ending.
        }

        Assert.InRange(extraEvents, 0, 1);
    }

    [Fact]
    public async Task GetOrderEvents_WithoutToken_ReturnsUnauthorized()
    {
        using var client = CreateClient();

        var response = await client.GetAsync("/api/pedidos/1/eventos");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetOrderEvents_WithoutOrdersReadScope_ReturnsForbidden()
    {
        using var ownerClient = CreateClient($"sse-scope-owner-{Guid.NewGuid():N}", ReadWriteScopes);
        var orderId = await CreateOrderAsync(ownerClient);

        using var deniedClient = CreateClient($"sse-scope-{Guid.NewGuid():N}", WriteScopes);
        var response = await deniedClient.GetAsync($"/api/pedidos/{orderId}/eventos");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetOrderEvents_ForAnotherUsersOrder_ReturnsNotFound()
    {
        using var ownerClient = CreateClient($"sse-owner-{Guid.NewGuid():N}", ReadWriteScopes);
        using var otherClient = CreateClient($"sse-other-{Guid.NewGuid():N}", ReadScopes);
        var orderId = await CreateOrderAsync(ownerClient);

        var response = await otherClient.GetAsync($"/api/pedidos/{orderId}/eventos");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

/// <summary>
/// Keeps the event names in one place without exposing the production constants
/// as part of the test contract.
/// </summary>
internal static class OrderEventFeedTestNames
{
    public const string Snapshot = "pedido";
    public const string Status = "estado";
    public const string Heartbeat = "heartbeat";
}
