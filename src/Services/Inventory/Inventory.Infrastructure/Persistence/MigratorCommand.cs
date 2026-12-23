using Common.Infrastructure.Migration;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Persistence;

/// <summary>§7.4's timeout, retry and shared runner, for the migrator §4.2 keeps from Common.Infrastructure.</summary>
public static class MigratorCommand
{
    public static int TimeoutSeconds => MigratorCommandTimeout.Seconds;

    public static SqlServerDbContextOptionsBuilder EnableRetry(SqlServerDbContextOptionsBuilder sql) =>
        sql.EnableTransientRetry();

    public static void AddRunner(IServiceCollection services) =>
        services.AddMigrationRunner<InventoryDbContext>("Inventory", seeds: true);

    /// <remarks>Called only when §14.3's gate is open, so a migrator that must not seed holds no seeder.</remarks>
    public static void AddSeeder<TSeeder>(IServiceCollection services, Func<TSeeder, CancellationToken, Task> seed)
        where TSeeder : class =>
        services.AddMigrationSeeder<InventoryDbContext, TSeeder>(seed);

    public static Task<int> RunAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<MigrationRunner<InventoryDbContext>>().RunAsync(ct);
}
