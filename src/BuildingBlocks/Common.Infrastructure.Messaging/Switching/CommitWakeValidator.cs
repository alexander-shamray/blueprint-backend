using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Common.Infrastructure.Switching;

/// <summary>Refuses a host whose <typeparamref name="TContext"/> does not carry the host's own
/// <typeparamref name="TInterceptor"/>, which would otherwise fall back to the tick unnoticed (ADR-228).</summary>
public class CommitWakeValidator<TContext, TInterceptor>(IServiceScopeFactory scopes, TInterceptor interceptor)
    : IHostedService
    where TContext : DbContext
    where TInterceptor : CommitWakeInterceptor
{
    /// <summary>What the refused host is told: the context, the interceptor it lacks and the call that adds
    /// it.</summary>
    protected virtual string Refusal =>
        $"{typeof(TContext).Name} does not carry this host's {typeof(TInterceptor).Name}, so a commit that leaves " +
        "its worker a row would not wake it and every row would wait for the tick. Call " +
        $"{nameof(CommitWakeExtensions.AddCommitWake)} for this context and leave its options as that call " +
        "configured them (ADR-228).";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();

        TContext db = scope.ServiceProvider.GetRequiredService<TContext>();

        // The instance, not the type: one built over another signal would wake nothing here.
        bool carried = db
            .GetService<IDbContextOptions>()
            .FindExtension<CoreOptionsExtension>()
            ?.Interceptors
            ?.Contains(interceptor) == true;

        if (!carried)
            throw new InvalidOperationException(Refusal);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
