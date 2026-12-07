using Payments.Application.Integration;
using Payments.Application.Intents.CapturePayment;
using Common.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Payments.Application;

/// <summary>The one registration method this layer exposes (§4.2), and the assembly's <c>typeof</c> anchor.</summary>
public static class DependencyInjection
{
    /// <param name="host">
    /// The worker keeps the handlers its loops dispatch and none the bus would call, since it has no bus (ADR-250,
    /// ADR-252).
    /// </param>
    public static IServiceCollection AddPaymentsApplication(this IServiceCollection services, PaymentsHost host)
    {
        services.AddPluggableFrom(typeof(DependencyInjection).Assembly);   // §6.2
        if (host == PaymentsHost.Worker)
            KeepNoBusHandler(services);

        services.AddDispatcher();

        // Explicit rather than scanned, beside the dispatcher it serves, as E.2.6's sample has it (§7.5).
        services.AddDomainEventDispatcher();

        // §9.3's allow-list, explicit so that what this service publishes is a decision, not a scan's finding.
        services.AddScoped<IIntegrationEventMapper, PaymentsIntegrationEventMapper>();

        // The clock (§5.4) and the request histogram (§13.3), which LoggingBehavior injects.
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RequestMetrics>();

        // ADR-261's captures, counted by the command both triggers send.
        services.AddSingleton<CaptureMetrics>();

        // Registration order is pipeline order; idempotency sits inside validation and outside the transaction (§6.3).
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(IdempotencyBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TransactionBehavior<,>));

        // Scoped, as a command is; only open generics inject it, so a missing one fails the first command.
        services.AddScoped<IdempotencyContext>();

        // E.2.6's sample line, over the assembly because there is no validator yet to anchor on.
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);
        return services;
    }

    private static void KeepNoBusHandler(IServiceCollection services)
    {
        ServiceDescriptor[] handlers =
        [
            .. services.Where(d =>
                d.ServiceType.IsGenericType &&
                d.ServiceType.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>))
        ];

        foreach (ServiceDescriptor descriptor in handlers)
            services.Remove(descriptor);
    }
}
