using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Common.Infrastructure.Outbox;

/// <summary>Refuses a host whose <typeparamref name="TContext"/> does not carry the host's own
/// <see cref="OutboxCommitInterceptor"/>, which would otherwise fall back to the tick unnoticed (ADR-228).</summary>
public sealed class OutboxWakeValidator<TContext>(IServiceScopeFactory scopes, OutboxCommitInterceptor interceptor)
    : IHostedService
    where TContext : DbContext
{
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
        {
            throw new InvalidOperationException(
                $"{typeof(TContext).Name} does not carry this host's {nameof(OutboxCommitInterceptor)}, so a commit " +
                $"that stages an outbox row would not wake {nameof(OutboxDispatcher)} and every row would wait " +
                $"for the tick. Call {nameof(OutboxWakeExtensions.AddOutboxWake)} for this context and leave its " +
                "options as that call configured them (ADR-228).");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
