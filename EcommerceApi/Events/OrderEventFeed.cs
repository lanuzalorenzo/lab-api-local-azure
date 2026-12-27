using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using EcommerceApi.Application.Orders;

namespace EcommerceApi.Events;

/// <summary>
/// Payload of every event in the order stream. Keeping a single payload shape
/// lets the client parse the stream with one JSON contract.
/// </summary>
public sealed record OrderEvent(
    string Tipo,
    int PedidoId,
    DateTimeOffset OcurridoEn,
    decimal Total,
    string? Estado);

/// <summary>
/// Produces the events of one order: a snapshot and a status event followed by
/// heartbeats until the caller disconnects. The cancellation token comes from
/// the HTTP request, so a closed connection ends the loop instead of leaving a
/// task attached to the response.
/// </summary>
public static class OrderEventFeed
{
    public const string SnapshotEvent = "pedido";
    public const string StatusEvent = "estado";
    public const string HeartbeatEvent = "heartbeat";

    public static async IAsyncEnumerable<SseItem<OrderEvent>> CreateAsync(
        OrderSummary order,
        TimeSpan heartbeatInterval,
        TimeProvider timeProvider,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var occurredAt = timeProvider.GetUtcNow();

        yield return new SseItem<OrderEvent>(
            new OrderEvent(SnapshotEvent, order.Id, occurredAt, order.Total, "creado"),
            SnapshotEvent);

        yield return new SseItem<OrderEvent>(
            new OrderEvent(StatusEvent, order.Id, occurredAt, order.Total, "confirmado"),
            StatusEvent);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(heartbeatInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            yield return new SseItem<OrderEvent>(
                new OrderEvent(HeartbeatEvent, order.Id, timeProvider.GetUtcNow(), order.Total, null),
                HeartbeatEvent);
        }
    }
}
