using System.Security.Claims;
using EcommerceApi.Application.Orders;
using EcommerceApi.Authorization;
using EcommerceApi.Events;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace EcommerceApi.Controllers;

/// <summary>
/// Streaming view of one order. The stream repeats the ownership check of the
/// REST read endpoint before it emits anything: an order owned by another user
/// is reported as 404 and never enters the event pipeline.
/// </summary>
[ApiController]
[Route("api/pedidos")]
[Authorize]
public class OrderEventsController : ControllerBase
{
    private readonly IGetOrderByIdHandler _getOrderById;
    private readonly OrderEventsOptions _options;
    private readonly TimeProvider _timeProvider;

    public OrderEventsController(
        IGetOrderByIdHandler getOrderById,
        IOptions<OrderEventsOptions> options,
        TimeProvider timeProvider)
    {
        _getOrderById = getOrderById;
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    private string CurrentUserId =>
        User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("oid")
        ?? User.FindFirstValue("sub")
        ?? throw new InvalidOperationException("The authenticated principal has no stable user identifier.");

    /// <summary>
    /// Streams the snapshot and status of an order as server-sent events, then
    /// keeps the connection alive with heartbeats until the client disconnects.
    /// </summary>
    [HttpGet("{id:int}/eventos")]
    [Authorize(Policy = ApiScopes.OrdersRead)]
    [Produces("text/event-stream")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> GetOrderEvents(int id, CancellationToken cancellationToken)
    {
        var order = await _getOrderById.HandleAsync(id, CurrentUserId, cancellationToken);
        if (order is null)
        {
            return Results.Problem(
                detail: $"Order with ID {id} not found",
                statusCode: StatusCodes.Status404NotFound,
                title: "Not found");
        }

        var heartbeatInterval = _options.HeartbeatInterval > TimeSpan.Zero
            ? _options.HeartbeatInterval
            : TimeSpan.FromSeconds(15);

        return TypedResults.ServerSentEvents(
            OrderEventStream.CreateAsync(order, heartbeatInterval, _timeProvider, cancellationToken));
    }
}
