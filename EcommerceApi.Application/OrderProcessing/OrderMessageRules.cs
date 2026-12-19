using EcommerceApi.Contracts;

namespace EcommerceApi.Application.OrderProcessing;

/// <summary>
/// One independent validation rule for an inbound order message. The handler
/// evaluates every rule so a rejected message reports all errors at once.
/// </summary>
public interface IOrderMessageRule
{
    IEnumerable<string> Validate(OrderCreatedV1 message, string brokerMessageId);
}

public static class OrderMessageRules
{
    public static IReadOnlyList<IOrderMessageRule> Default { get; } =
    [
        new MessageIdentityRule(),
        new OrderHeaderRule(),
        new OrderItemsRule(),
        new OrderTotalRule(),
    ];
}

public sealed class MessageIdentityRule : IOrderMessageRule
{
    public IEnumerable<string> Validate(OrderCreatedV1 message, string brokerMessageId)
    {
        if (!string.Equals(message.MessageId, brokerMessageId, StringComparison.Ordinal))
        {
            yield return "The payload message id does not match the broker message id.";
        }
    }
}

public sealed class OrderHeaderRule : IOrderMessageRule
{
    public IEnumerable<string> Validate(OrderCreatedV1 message, string brokerMessageId)
    {
        if (message.OrderId <= 0)
        {
            yield return "The order id must be positive.";
        }

        if (string.IsNullOrWhiteSpace(message.UserId))
        {
            yield return "The order must belong to a user.";
        }

        if (message.CreatedAt == default)
        {
            yield return "The creation timestamp is required.";
        }
    }
}

public sealed class OrderItemsRule : IOrderMessageRule
{
    public IEnumerable<string> Validate(OrderCreatedV1 message, string brokerMessageId)
    {
        if (message.Items.Count == 0)
        {
            yield return "The order must contain at least one item.";
            yield break;
        }

        foreach (var item in message.Items)
        {
            if (item.ProductId <= 0)
            {
                yield return "Every item must reference a positive product id.";
            }

            if (item.Quantity <= 0)
            {
                yield return "Every item quantity must be greater than zero.";
            }

            if (item.UnitPrice < 0m)
            {
                yield return "Every item price must be non-negative.";
            }
        }
    }
}

public sealed class OrderTotalRule : IOrderMessageRule
{
    public IEnumerable<string> Validate(OrderCreatedV1 message, string brokerMessageId)
    {
        var expectedTotal = decimal.Round(
            message.Items.Sum(item => item.UnitPrice * item.Quantity),
            2,
            MidpointRounding.AwayFromZero);

        if (message.Total < 0m || message.Total != expectedTotal)
        {
            yield return "The total does not match the sum of the items.";
        }
    }
}
