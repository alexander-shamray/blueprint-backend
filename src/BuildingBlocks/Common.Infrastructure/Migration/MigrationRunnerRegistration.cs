using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Common.Infrastructure.Migration;

/// <summary>What a service's <c>MigratorCommand</c> registers on the migrator's behalf (§4.2, §7.4).</summary>
public static class MigrationRunnerRegistration
{
    extension(IServiceCollection services)
    {
        /// <summary>The shared runner, scoped like the context it migrates.</summary>
        public IServiceCollection AddMigrationRunner<TContext>(string schema, bool seeds = false)
            where TContext : DbContext
        {
            services.AddSingleton(new MigrationSubject<TContext>(schema, seeds));
            services.AddScoped<MigrationRunner<TContext>>();
            return services;
        }

        /// <summary>§14.3's seeder and the step that runs it, for a migrator whose gate is open.</summary>
        public IServiceCollection AddMigrationSeeder<TContext, TSeeder>(Func<TSeeder, CancellationToken, Task> seed)
            where TContext : DbContext
            where TSeeder : class
        {
            services.AddScoped<TSeeder>();
            services.AddScoped(provider =>
                new MigrationSeed<TContext>(ct => seed(provider.GetRequiredService<TSeeder>(), ct)));
            return services;
        }
    }
}
