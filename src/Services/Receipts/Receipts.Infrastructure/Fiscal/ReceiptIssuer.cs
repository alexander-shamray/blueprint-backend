using System.Diagnostics;
using Common.Application;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Receipts.Application.Fiscal;
using Receipts.Application.Fiscal.RecordReceiptOutcome;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;
using Receipts.Infrastructure.Persistence;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>Asks the fiscal channel for each receipt that is due, and records what it answered (ADR-357).</summary>
/// <remarks>Each call is outside any unit of work (§6.3), and a crash before the commit repeats it under its key.
/// </remarks>
internal sealed class ReceiptIssuer(
    IServiceScopeFactory scopes,
    ReceiptClaims claims,
    FiscalChannels channels,
    FiscalRoutes routes,
    FiscalMetrics metrics,
    IOptions<FiscalOptions> options,
    TimeProvider clock,
    ILogger<ReceiptIssuer> log,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; this host registers none, so here nothing does.</summary>
    public const string Name = "receipt-issuer";

    private static readonly Action<ILogger, Guid, Guid, Exception?> AskFailed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(AskFailed)),
            "Receipt {ReceiptId} for order {OrderId} was not issued yet; it backs off.");

    private static readonly Action<ILogger, Guid, Guid, TimeSpan, Exception?> GaveUp =
        LoggerMessage.Define<Guid, Guid, TimeSpan>(
            LogLevel.Error,
            new EventId(2, nameof(GaveUp)),
            "The fiscal channel gave no answer for receipt {ReceiptId} of order {OrderId} within {GiveUpAge}; it is " +
            "not asked again, and a person has to settle it.");

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> Refused =
        LoggerMessage.Define<Guid, Guid, string>(
            LogLevel.Error,
            new EventId(3, nameof(Refused)),
            "Receipt {ReceiptId} of order {OrderId} was refused as {Reason}; it is not asked for again, and a person " +
            "has to settle it.");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(4, nameof(PassFailed)),
            "Issuing receipts failed; retrying next pass.");

    private bool _filled;

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => TimeSpan.FromSeconds(5);

    // At once only while the channel answers: one that is down is asked at the tick's pace.
    protected override bool PassFilled => _filled;

    protected override TimeProvider TimerClock => clock;

    protected override Task RunPassAsync(CancellationToken stoppingToken) => RunOnceAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);

    /// <summary>One pass, which tests drive rather than race a timer (§12.4).</summary>
    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        _filled = false;

        IReadOnlyList<ReceiptWork> claimed = await claims.ClaimAsync(ct);
        int answered = 0;
        foreach (ReceiptWork work in claimed)
        {
            // A child of the write that made the receipt due, so the call and what it ends in join that trace (§9.4).
            using Activity? span = new StagedTrace(work.TraceParent, work.TraceState).StartClaimed("receipt issue");
            span?.SetTag("receipts.receipt.id", work.ReceiptId);

            // A scope a row, so a row that throws hands the next none of its tracked state.
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            if (await IssueAsync(scope.ServiceProvider, work, span, ct))
                answered++;
        }

        _filled = claimed.Count == ReceiptClaims.BatchSize && answered > 0;
        return answered;
    }

    private async Task<bool> IssueAsync(
        IServiceProvider services,
        ReceiptWork work,
        Activity? span,
        CancellationToken ct)
    {
        FiscalAnswer? answer;
        try
        {
            answer = await AskAsync(services, work, ct);
        }
        // Anything, since a receipt this host cannot even state has to reach a person at the same age.
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            span?.SetStatus(ActivityStatusCode.Error);
            AskFailed(log, work.ReceiptId, work.OrderId, e);

            // After a try and never before one, so a worker that was down for longer gives nothing up unasked.
            if (clock.GetUtcNow() - work.FirstAskedAt < options.Value.GiveUpAge)
            {
                await claims.BackOffAsync(work, ct);
                return false;
            }

            answer = null;
        }

        Result recorded = await services.GetRequiredService<IDispatcher>().SendAsync(
            new RecordReceiptOutcomeCommand(new ReceiptId(work.ReceiptId), work.LockedUntil, answer),
            ct);

        // The lease lapsed meanwhile, and the pass that holds it now will be given the same answer.
        if (recorded.IsFailure)
            return false;

        switch (answer)
        {
            case null:
                metrics.Ended(ReceiptState.Abandoned);
                GaveUp(log, work.ReceiptId, work.OrderId, options.Value.GiveUpAge, null);
                return false;
            case FiscalAnswer.Refused refused:
                metrics.Ended(ReceiptState.Refused);
                Refused(log, work.ReceiptId, work.OrderId, refused.Reason, null);
                return true;
            default:
                metrics.Ended(ReceiptState.Issued);
                return true;
        }
    }

    private async Task<FiscalAnswer> AskAsync(IServiceProvider services, ReceiptWork work, CancellationToken ct)
    {
        ReceiptsDbContext db = services.GetRequiredService<ReceiptsDbContext>();
        ReceiptId id = new(work.ReceiptId);
        OrderId orderId = new(work.OrderId);

        // No lock: a receipt's content is final once it is due (ADR-354), and the sale's was issued before the claim.
        Receipt receipt = await db.Receipts.AsNoTracking().SingleAsync(r => r.Id == id, ct);
        OrderRecord order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, ct);
        var sale = await db.Receipts
            .AsNoTracking()
            .Where(r => r.Order == orderId && r.Kind == ReceiptKind.Sale)
            .Select(r => new
            {
                Receipt = r,
                Channel = EF.Property<string?>(r, ReceiptConfiguration.FiscalChannel)
            })
            .SingleAsync(ct);

        // A refund follows its sale, whose reference only the channel that issued it knows (ADR-363).
        string? channel = work.FiscalChannel ?? sale.Channel ?? routes.For(sale.Receipt.Payments);
        if (channel is null)
            return new FiscalAnswer.Refused(ReceiptRefusals.PaymentsApart);

        if (order.ReturnedOn(receipt) is not { } returned)
            return new FiscalAnswer.Refused(ReceiptRefusals.LineNotPacked);

        IFiscalChannel fiscal = channels.For(channel);
        if (work.FiscalChannel is null)
            await claims.GiveAsync(work, channel, ct);

        string? saleReference = receipt.Kind is ReceiptKind.Sale ? null : sale.Receipt.FiscalReference;
        FiscalRequest request = new(receipt, saleReference, order.StatedOn(receipt), returned);

        long started = clock.GetTimestamp();
        string outcome = FiscalMetrics.Unavailable;
        try
        {
            FiscalAnswer answer = await fiscal.IssueAsync(request, ct);
            outcome = FiscalMetrics.Tag(
                answer is FiscalAnswer.Issued ? ReceiptState.Issued : ReceiptState.Refused);
            return answer;
        }
        finally
        {
            metrics.Answered(outcome, clock.GetElapsedTime(started));
        }
    }
}
