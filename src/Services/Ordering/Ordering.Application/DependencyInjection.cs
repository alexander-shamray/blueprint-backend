using Ordering.Application.Carts.GetCart;
using Ordering.Application.Integration;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.RegularPurchases;
using Common.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Ordering.Application;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddOrderingApplication(this IServiceCollection services)
    {
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);   // §6.2
        services.AddDispatcher();

        // Explicit rather than scanned, beside the dispatcher it serves, as E.2.6's sample has it (§7.5).
        services.AddDomainEventDispatcher();

        // §9.3's allow-list, explicit so that what this service publishes is a decision, not a scan's finding.
        services.AddScoped<IIntegrationEventMapper, OrderingIntegrationEventMapper>();

        // What an order costs, for the quote and the order alike, and the step its charges come from (ADR-345).
        services.AddScoped<OrderPricer>();
        services.AddScoped<CartPricer>();   // ADR-349
        services.AddScoped<RegularPurchaseProfiler>();   // ADR-353
        services.AddSingleton<IPricingStep, BuiltInPricing>();
        services.AddScoped<PricedOrderContext>();

        // The clock (§5.4) and the request histogram (§13.3), which LoggingBehavior injects.
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RequestMetrics>();

        // §13.3's business instruments; Infrastructure's projection is the only caller (§6.6).
        services.AddSingleton<OrderMetrics>();

        // Registration order is pipeline order; idempotency sits inside validation and outside the transaction (§6.3).
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(IdempotencyBehavior<,>));
        // One command's own: outside the transaction, since it may wait on a third party, and inside the claim, so a
        // replay asks nobody (ADR-347).
        services.AddScoped<IPipelineBehavior<PlaceOrderCommand, Result<Guid>>, PlaceOrderPricing>();
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TransactionBehavior<,>));

        // Scoped, as a command is; only open generics inject it, so a missing one fails the first command.
        services.AddScoped<IdempotencyContext>();

        // E.2.6's sample line, anchored on a validator: losing the last one fails the build, not silently.
        services.AddValidatorsFromAssemblyContaining<PlaceOrderValidator>();
        return services;
    }
}
