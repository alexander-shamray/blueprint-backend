using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;
using Payments.Infrastructure.Persistence;

namespace Payments.Infrastructure.Provider;

/// <summary>Names, once at start, each channel an open intent names that this host does not configure.</summary>
/// <remarks>
/// ADR-234: a payment keeps its channel's name, so a host that drops one faults its cancellation. Logged, not
/// refused: the read needs the database, which start does not wait for. Public for <c>Program</c>'s reason (§4.2).
/// </remarks>
public sealed partial class ChannelCoverageCheck(
    IServiceScopeFactory scopes,
    IPaymentChannels channels,
    ILogger<ChannelCoverageCheck> logger) : BackgroundService
{
    /// <summary>The channels open intents name that no configured channel holds, in ordinal order.</summary>
    /// <remarks>
    /// Open: pending, or due on delivery (ADR-271); held and not voided; captured, which a refund may call; unreturned
    /// with a refund the loop asks about (ADR-258); or cancelled with a check still owed (ADR-252).
    /// </remarks>
    public async Task<IReadOnlyList<string>> UnconfiguredAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();

        List<string> named = await db.PaymentIntents
            .Where(i => i.Status == PaymentIntentStatus.Pending ||
                        i.Status == PaymentIntentStatus.Captured ||
                        i.Status == PaymentIntentStatus.OnDelivery ||
                        (i.Status == PaymentIntentStatus.Cancelled && i.NextCheckAt != null) ||
                        (i.Status == PaymentIntentStatus.Unreturned &&
                         db.Refunds.Any(r => r.Order == i.Order && r.Sequence == i.Sequence &&
                                               r.Status == RefundStatus.Accepted)) ||
                        (i.Status == PaymentIntentStatus.Authorised &&
                         !db.Refunds.Any(r => r.Order == i.Order && r.Sequence == i.Sequence)))
            .Select(i => i.Channel)
            .Distinct()
            .ToListAsync(ct);

        return [.. named.Where(name => !channels.Holds(name)).Order(StringComparer.Ordinal)];
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IReadOnlyList<string> unconfigured;
        try
        {
            unconfigured = await UnconfiguredAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Every failure, a spent retry strategy's included: §13.5 stops the host on an escaped one, and an
            // unreachable database is readiness's to report, not this check's.
            LogUnchecked(logger, ex);
            return;
        }

        foreach (string channel in unconfigured)
            LogUnconfigured(logger, channel);
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Open payments name channel {Channel}, which Payments:Channels does not configure (ADR-234)")]
    private static partial void LogUnconfigured(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The channels open payments name could not be checked")]
    private static partial void LogUnchecked(ILogger logger, Exception exception);
}
