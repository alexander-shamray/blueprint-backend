using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Common.Infrastructure.Processes;

public static class ProcessRegistrationExtensions
{
    /// <summary>Registers a process's stats and the gauge that reads them, so neither is there without the
    /// other (§13.6).</summary>
    public static IServiceCollection AddProcessStats(
        this IServiceCollection services,
        Func<IServiceProvider, IProcessStats> stats)
    {
        services.AddSingleton(stats);
        services.TryAddSingleton<ProcessMetrics>();

        return services;
    }
}
