using System.Diagnostics;
using Common.Application;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Payments.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ReconcilePayment;
using Payments.Domain.Intents;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>Claims the intents a check is owed for and has each reconciled with its provider (ADR-252).</summary>
/// <remarks>
/// The loop holds no rule of its own: what an answer means is <see cref="ReconcilePaymentCommand"/>'s, and the
/// claim only says which payment is asked about next and when again.
/// </remarks>
public sealed class ReconciliationWorker(
    IServiceScopeFactory scopes,
    ILogger<ReconciliationWorker> log,
    IOptions<ReconciliationOptions> options,
    TimeProvider clock,
    ReconciliationMetrics metrics,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name an operator lists to switch the reconciliation pass off (ADR-113).</summary>
    public const string Name = "payments-reconciliation";

    /// <summary>What a check that threw, or that its command refused, is counted as.</summary>
    public const string Fault = "fault";

    private static readonly Action<ILogger, Guid, string, Exception?> CheckFailed =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Warning,
            new EventId(1, nameof(CheckFailed)),
            "Reconciling the payment for order {OrderId} on channel {Channel} failed; the row backs off.");

    private static readonly Action<ILogger, Guid, string, Exception?> CheckRefused =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Warning,
            new EventId(2, nameof(CheckRefused)),
            "Reconciling the payment for order {OrderId} was refused with {Code}; the row backs off.");

    private static readonly Action<ILogger, Exception?> ClaimFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(3, nameof(ClaimFailed)),
            "Reconciliation claim failed; retrying next tick.");

    private static readonly Action<ILogger, Guid, Exception?> ReleaseFailed =
        LoggerMessage.Define<Guid>(
            LogLevel.Error,
            new EventId(4, nameof(ReleaseFailed)),
            "Releasing the payment for order {OrderId} failed; it is asked about again when its lease lapses.");

    private static readonly Action<ILogger, Guid, string, Exception?> NeedsAPerson =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Error,
            new EventId(5, nameof(NeedsAPerson)),
            "Reconciling the payment for order {OrderId} on channel {Channel} found money a person must look at.");

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => options.Value.Tick;

    protected override TimeProvider TimerClock => clock;

    // No pass before its tick, however full the last: the batch and the tick are what a provider is asked at.
    protected override Task RunPassAsync(CancellationToken stoppingToken) => RunOnceAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => ClaimFailed(log, exception);

    /// <summary>One claim-and-ask pass, public so tests drive it rather than race a timer (§12.4).</summary>
    /// <returns>What each claimed payment's check came to, in the order they were asked.</returns>
    public async Task<IReadOnlyList<string>> RunOnceAsync(CancellationToken ct)
    {
        ReconciliationOptions pace = options.Value;
        ReconciliationPacing pacing = new(pace.Interval, pace.MaxInterval);

        await using AsyncServiceScope claimScope = scopes.CreateAsyncScope();
        ReconciliationClaims claims = claimScope.ServiceProvider.GetRequiredService<ReconciliationClaims>();

        IReadOnlyList<ReconciliationWork> claimed = await claims.ClaimAsync(clock.GetUtcNow(), ct);
        List<string> outcomes = new(claimed.Count);

        foreach (ReconciliationWork work in claimed)
        {
            // Linked, not parented, as a tracking poll is: an accepted refund is checked until its provider answers,
            // and as children the checks would stretch the order's trace (§9.4).
            using Activity? span = new StagedTrace(work.TraceParent, work.TraceState).StartLinked("payment reconcile");
            span?.SetTag("payments.order.id", work.OrderId);

            DateTimeOffset now = clock.GetUtcNow();
            bool cancelled = work.Status == nameof(PaymentIntentStatus.Cancelled);

            // Pending alone: a captured payment's check is for its refund, and its age no payment waiting (ADR-258).
            if (work.Status == nameof(PaymentIntentStatus.Pending))
                metrics.PendingFor(work.Channel, now - work.CreatedAt);

            string outcome = await CheckAsync(work, cancelled && now - work.CreatedAt >= pace.CancelledGrace, ct);

            if (outcome == Fault)
                span?.SetStatus(ActivityStatusCode.Error);

            outcomes.Add(outcome);
            metrics.Checked(work.Channel, outcome);

            // Its own catch, so a database fault here is named as the release's rather than the claim's.
            try
            {
                DateTimeOffset next = now + ReconciliationSchedule.Delay(work.CheckAttempts, outcome, pacing);

                // A pass that finds late money makes its own row due before it asks for the return, and may fault
                // there. Only a cancelled payment has such money (ADR-255), so any fault on one backs off, whoever
                // made it due.
                bool paced = outcome is ReconciliationOutcomes.Returning or ReconciliationOutcomes.Unreturned ||
                    (cancelled && outcome == Fault);
                await claims.ReleaseAsync(
                    work.Payment,
                    work.LockedUntil,
                    paced ? null : work.NextCheckAt,
                    next,
                    ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                ReleaseFailed(log, work.OrderId, ex);
            }
        }

        return outcomes;
    }

    private async Task<string> CheckAsync(ReconciliationWork work, bool closing, CancellationToken ct)
    {
        // A scope per row, so a row that throws mid-write hands the next none of its tracked state.
        await using AsyncServiceScope row = scopes.CreateAsyncScope();

        try
        {
            Result<string> result = await row.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
                new ReconcilePaymentCommand(
                    work.Payment,
                    work.Channel,
                    work.Reference,
                    work.Amount,
                    work.Currency,
                    closing,
                    work.RefundIdKey,
                    work.EndedReason),
                ct);

            if (result.IsSuccess)
                return result.Value;

            CheckRefused(log, work.OrderId, result.Error.Code, null);
            return Fault;
        }
        catch (PaymentMismatchException ex)
        {
            // ADR-246: the fault is where a person learns of the money, and this host has no error queue to say it.
            NeedsAPerson(log, work.OrderId, work.Channel, ex);
            return ReconciliationOutcomes.Mismatch;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The token, not the type: an outage, a refused credential and a defect all back the row off.
            CheckFailed(log, work.OrderId, work.Channel, ex);
            return Fault;
        }
    }
}
