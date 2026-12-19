using EcommerceApi.Application.OrderProcessing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EcommerceApi.Tests;

public sealed class OrderProcessingCompositionTests
{
    [Fact]
    public void ApiHost_ComposesTheHandlerWithTheDefaultRules()
    {
        using var factory = new ApiFactory();
        using var scope = factory.Services.CreateScope();

        var handler = scope.ServiceProvider.GetRequiredService<IProcessOrderHandler>();
        var rules = scope.ServiceProvider.GetServices<IOrderMessageRule>().ToArray();

        Assert.IsType<ProcessOrderHandler>(handler);
        Assert.Equal(
            OrderMessageRules.Default.Select(rule => rule.GetType()),
            rules.Select(rule => rule.GetType()));
    }
}
