using Common.Infrastructure.Switching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Common.Infrastructure.Outbox;

/// <summary>Refuses a host whose <typeparamref name="TContext"/> does not carry the host's own
/// <see cref="OutboxCommitInterceptor"/>, which would otherwise fall back to the tick unnoticed (ADR-228).</summary>
public sealed class OutboxWakeValidator<TContext>(IServiceScopeFactory scopes, OutboxCommitInterceptor interceptor)
    : CommitWakeValidator<TContext, OutboxCommitInterceptor>(scopes, interceptor)
    where TContext : DbContext
{
    protected override string Refusal =>
        $"{typeof(TContext).Name} does not carry this host's {nameof(OutboxCommitInterceptor)}, so a commit " +
        $"that stages an outbox row would not wake {nameof(OutboxDispatcher)} and every row would wait " +
        $"for the tick. Call {nameof(OutboxWakeExtensions.AddOutboxWake)} for this context and leave its " +
        "options as that call configured them (ADR-228).";
}
