// Removed with: Ordering
using Web.Bff.Observability;
using Web.Bff.Privacy;

namespace Web.Bff.Orders;

/// <summary>What ADR-051's projection needs beside the handlers, which the bus's scan finds.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddOrderProjection(this IServiceCollection services)
    {
        // The projection asks its own audit rows after each write that names a customer (ADR-097).
        services.AddSingleton<IErasedSubjects, SqlErasedSubjects>();

        // An erasure takes the customer's orders here too (ADR-092).
        services.AddScoped<IErasureStep, OrderErasure>();

        // The unattributed gauge, and the start-time construction §13.6 asks of every instrument.
        services.AddSingleton<IProjectionStats, ProjectionStats>();
        services.AddSingleton<ProjectionMetrics>();
        services.AddHostedService<ProjectionMetricsInitialiser>();

        return services;
    }
}
