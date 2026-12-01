using Common.Infrastructure.Migration;
using Microsoft.Extensions.DependencyInjection;

namespace Ordering.Infrastructure.Persistence;

/// <summary>§7.4's timeout and shared runner, for the migrator §4.2 keeps from Common.Infrastructure.</summary>
public static class MigratorCommand
{
    public static int TimeoutSeconds => MigratorCommandTimeout.Seconds;

    public static void AddRunner(IServiceCollection services) =>
        services.AddMigrationRunner<OrderingDbContext>("Ordering");

    public static Task<int> RunAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<MigrationRunner<OrderingDbContext>>().RunAsync(ct);
}
