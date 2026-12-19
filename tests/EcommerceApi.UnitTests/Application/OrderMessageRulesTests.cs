using EcommerceApi.Application.OrderProcessing;
using EcommerceApi.Contracts;
using Xunit;

namespace EcommerceApi.UnitTests.Application;

public sealed class OrderMessageRulesTests
{
    private static OrderCreatedV1 ValidMessage() =>
        new(
            "1:v1",
            1,
            "user-1",
            new DateTime(2026, 10, 22, 10, 0, 0, DateTimeKind.Utc),
            [new OrderCreatedLineV1(1, 100m, 1), new OrderCreatedLineV1(2, 10m, 2)],
            120m);

    [Fact]
    public void DefaultRules_WithValidMessage_ProduceNoErrors()
    {
        var message = ValidMessage();

        var errors = OrderMessageRules.Default
            .SelectMany(rule => rule.Validate(message, "1:v1"))
            .ToList();

        Assert.Empty(errors);
    }

    [Fact]
    public void MessageIdentityRule_WhenBrokerAndPayloadDiffer_ReportsMismatch()
    {
        var errors = new MessageIdentityRule().Validate(ValidMessage(), "other-id").ToList();

        Assert.Single(errors);
        Assert.Contains("message id", errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OrderHeaderRule_WithMissingFields_ReportsEachViolation()
    {
        var message = ValidMessage() with
        {
            OrderId = 0,
            UserId = " ",
            CreatedAt = default
        };

        var errors = new OrderHeaderRule().Validate(message, "1:v1").ToList();

        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void OrderItemsRule_WithEmptyItems_ReportsMissingItem()
    {
        var message = ValidMessage() with { Items = [] };

        var errors = new OrderItemsRule().Validate(message, "1:v1").ToList();

        Assert.Single(errors);
        Assert.Contains("at least one item", errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OrderItemsRule_WithInvalidItem_ReportsEachViolation()
    {
        var message = ValidMessage() with
        {
            Items = [new OrderCreatedLineV1(0, -1m, 0)]
        };

        var errors = new OrderItemsRule().Validate(message, "1:v1").ToList();

        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void OrderTotalRule_WhenTotalDoesNotMatchItems_ReportsMismatch()
    {
        var errors = new OrderTotalRule().Validate(ValidMessage() with { Total = 119.99m }, "1:v1").ToList();

        Assert.Single(errors);
        Assert.Contains("total", errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OrderTotalRule_WhenTotalIsNegative_ReportsMismatch()
    {
        var errors = new OrderTotalRule().Validate(ValidMessage() with { Total = -120m }, "1:v1").ToList();

        Assert.Single(errors);
    }
}
