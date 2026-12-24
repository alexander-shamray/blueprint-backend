using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Common.Infrastructure.Switching;

/// <summary>The one line a service adds so a commit wakes a worker of its own (ADR-228).</summary>
public static class CommitWakeExtensions
{
    /// <summary>Registers the signal a worker waits on, the interceptor that raises it on
    /// <typeparamref name="TContext"/>, and the check that the context carries it.</summary>
    /// <remarks>A worker whose constructor takes <typeparamref name="TSignal"/> cannot be built in a host that
    /// leaves this call out (ADR-228).</remarks>
    public static IServiceCollection AddCommitWake<TContext, TSignal, TInterceptor>(this IServiceCollection services)
        where TContext : DbContext
        where TSignal : PassSignal
        where TInterceptor : CommitWakeInterceptor
    {
        services.AttachCommitWake<TContext, TSignal, TInterceptor>();
        services.AddHostedService<CommitWakeValidator<TContext, TInterceptor>>();

        return services;
    }

    /// <summary>The signal and the interceptor alone, for a caller that registers a validator of its own.</summary>
    internal static void AttachCommitWake<TContext, TSignal, TInterceptor>(this IServiceCollection services)
        where TContext : DbContext
        where TSignal : PassSignal
        where TInterceptor : CommitWakeInterceptor
    {
        services.TryAddSingleton<TSignal>();
        services.TryAddSingleton<TInterceptor>();

        services.ConfigureDbContext<TContext>((provider, options) =>
            options.AddInterceptors(provider.GetRequiredService<TInterceptor>()));
    }
}
