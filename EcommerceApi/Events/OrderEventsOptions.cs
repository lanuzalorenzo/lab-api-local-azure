namespace EcommerceApi.Events;

/// <summary>
/// Tunables for the order event stream. The heartbeat keeps proxies and load
/// balancers from closing an idle connection; it is configurable so tests can
/// observe it without waiting the production interval.
/// </summary>
public sealed class OrderEventsOptions
{
    public const string SectionName = "OrderEvents";

    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);
}
