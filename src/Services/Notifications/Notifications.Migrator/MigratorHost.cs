using Notifications.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Notifications.Migrator;

/// <summary>The §7.4 job host, outside <c>Program.cs</c> so a test can drive the wiring the Job runs.</summary>
public static class MigratorHost
{
    public static IHost Build(string[] args)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        // ADR-079, checked here: Program.cs never starts this host, so a start-up validator would never run.
        if (MigratorTransport.Refusal(builder.Configuration, builder.Environment) is { } refusal)
            throw new InvalidOperationException(refusal);

        // §7.1's migrator identity, the only one with DDL. Reading the runtime key here would reduce the two
        // principals to a naming convention.
        builder.Services.AddDbContext<NotificationsDbContext>(o =>
            o.UseSqlServer(
                builder.Configuration.GetConnectionString("NotificationsMigrator"),
                sql => MigratorCommand.EnableRetry(sql).CommandTimeout(MigratorCommand.TimeoutSeconds)));

        MigratorCommand.AddRunner(builder.Services);

        return builder.Build();
    }
}
