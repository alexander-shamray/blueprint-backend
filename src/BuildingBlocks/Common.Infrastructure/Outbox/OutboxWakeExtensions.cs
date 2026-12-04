using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Common.Infrastructure.Outbox;

/// <summary>The one line a service adds so a commit wakes §9.4's dispatcher (ADR-228).</summary>
public static class OutboxWakeExtensions
{
    /// <summary>Registers the signal <see cref="OutboxDispatcher"/> waits on, the interceptor that raises it on
    /// <typeparamref name="TContext"/>, and the check that the context carries it.</summary>
    /// <remarks>A host that registers the dispatcher without this call fails to build it, for want of the
    /// signal (ADR-228).</remarks>
    public static IServiceCollection AddOutboxWake<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        services.TryAddSingleton<OutboxSignal>();
        services.TryAddSingleton<OutboxCommitInterceptor>();

        services.ConfigureDbContext<TContext>((provider, options) =>
            options.AddInterceptors(provider.GetRequiredService<OutboxCommitInterceptor>()));

        services.AddHostedService<OutboxWakeValidator<TContext>>();

        return services;
    }
}
