using EcommerceApi.Application.OrderProcessing;
using Microsoft.Extensions.DependencyInjection;

namespace EcommerceApi.Infrastructure.Processing;

/// <summary>
/// Registers the order message handler and every default validation rule from
/// one list, so the API and the Function cannot drift apart.
/// </summary>
public static class OrderProcessingServiceCollectionExtensions
{
    public static IServiceCollection AddOrderProcessing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        foreach (var rule in OrderMessageRules.Default)
        {
            services.AddSingleton<IOrderMessageRule>(rule);
        }

        services.AddSingleton<IProcessOrderHandler, ProcessOrderHandler>();
        return services;
    }
}
