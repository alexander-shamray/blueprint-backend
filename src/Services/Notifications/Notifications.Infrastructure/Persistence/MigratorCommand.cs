using Common.Infrastructure.Migration;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Notifications.Infrastructure.Persistence;

/// <summary>§7.4's timeout and runner, §6.3's retry, for the migrator §4.2 keeps from Common.Infrastructure.</summary>
public static class MigratorCommand
{
    public static int TimeoutSeconds => MigratorCommandTimeout.Seconds;

    public static SqlServerDbContextOptionsBuilder EnableRetry(SqlServerDbContextOptionsBuilder sql) =>
        sql.EnableTransientRetry();

    public static void AddRunner(IServiceCollection services) =>
        services.AddMigrationRunner<NotificationsDbContext>("Notifications");

    public static Task<int> RunAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<MigrationRunner<NotificationsDbContext>>().RunAsync(ct);
}
