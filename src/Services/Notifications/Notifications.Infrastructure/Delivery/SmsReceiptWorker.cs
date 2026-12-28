using System.Diagnostics;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Notifications.Application.Delivery;
using Notifications.Application.Preferences;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Sms;

namespace Notifications.Infrastructure.Delivery;

/// <summary>Reads each accepted text's status from its provider until the status ends it, or the reads do.</summary>
/// <remarks>
/// A loop of its own beside <see cref="SendWorker"/>, so a read never holds a send; the provider's breaker parks
/// both. The figures are the protocol document's <c>x-caller</c>, which a test holds to these (ADR-294).
/// </remarks>
public sealed class SmsReceiptWorker(
    IServiceScopeFactory scopes,
    ILogger<SmsReceiptWorker> log,
    IOptions<SendPacingOptions> pacing,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name an operator lists to switch the reads off (ADR-113).</summary>
    public const string Name = "sms-receipt-worker";

    /// <summary>Texts one pass reads at once by default; a pass lasts as long as its slowest read.</summary>
    /// <remarks><see cref="SendPacingOptions"/> carries the batch, lease and tick a host runs on (ADR-157).</remarks>
    public const int ClaimBatchSize = 10;

    /// <summary>Above <see cref="SmsHop.TotalRequestTimeout"/>, the one call a row makes.</summary>
    public const int LeaseSeconds = 30;

    /// <summary>How often the pass claims.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    /// <summary>The least time between two reads of one text, the first counted from its accept.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    /// <summary>How long past the time a text gives up it is still read, for a status the provider ends late.</summary>
    public static readonly TimeSpan ReadAfterExpiry = TimeSpan.FromHours(1);

    /// <summary>How long a pass under way at a stop runs before its token fires; above one row's call.</summary>
    public static readonly TimeSpan DrainBudget = TimeSpan.FromSeconds(25);

    /// <summary>What a pass under way at a stop leaves of the host's drain for its last commit (§15.3).</summary>
    public static readonly TimeSpan CommitRoom = TimeSpan.FromSeconds(5);

    // CA1848 (ADR-019); a line names a text by its ids alone, never by its number (§13.4).
    private static readonly Action<ILogger, Exception?> ClaimFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(ClaimFailed)),
            "SMS status claim failed; retrying next tick.");

    private static readonly Action<ILogger, string, DateTimeOffset?, Exception?> Parked =
        LoggerMessage.Define<string, DateTimeOffset?>(
            LogLevel.Debug,
            new EventId(2, nameof(Parked)),
            "The {Lane} breaker is open until {ParkedUntil}; no status is read from that provider.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> PassFailed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Error,
            new EventId(3, nameof(PassFailed)),
            "SMS status read for notification {NotificationId} on order {OrderId} failed; the row backs off.");

    private static readonly Action<ILogger, Guid, Guid, SmsFault, Exception?> Unavailable =
        LoggerMessage.Define<Guid, Guid, SmsFault>(
            LogLevel.Warning,
            new EventId(4, nameof(Unavailable)),
            "The status read for notification {NotificationId} on order {OrderId} met the SMS provider unavailable " +
            "({Cause}); the row backs off.");

    private static readonly Action<ILogger, Guid, Guid, SmsFault, Exception?> Refused =
        LoggerMessage.Define<Guid, Guid, SmsFault>(
            LogLevel.Error,
            new EventId(5, nameof(Refused)),
            "The SMS provider refused the status read for notification {NotificationId} on order {OrderId} as a " +
            "deployment fault ({Cause}); the row backs off until the key, the address or the provider is fixed.");

    private static readonly Action<ILogger, Guid, Guid, NotificationStatus, Exception?> Ended =
        LoggerMessage.Define<Guid, Guid, NotificationStatus>(
            LogLevel.Information,
            new EventId(6, nameof(Ended)),
            "Notification {NotificationId} on order {OrderId} ended {Status} on its provider's status.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> Unconfirmed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Information,
            new EventId(7, nameof(Unconfirmed)),
            "Notification {NotificationId} on order {OrderId} ended its status reads with no final status; it " +
            "is sent, and nothing is known of the handset.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> Outgrown =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Information,
            new EventId(8, nameof(Outgrown)),
            "Notification {NotificationId} on order {OrderId} moved beneath this pass; it is left as it stands.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> BackOffFailed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Error,
            new EventId(9, nameof(BackOffFailed)),
            "Backoff for notification {NotificationId} on order {OrderId} failed; its lease lapses and a later pass " +
            "reclaims it.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> HandedOn =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Information,
            new EventId(10, nameof(HandedOn)),
            "The first SMS provider reported notification {NotificationId} on order {OrderId} failed; it is handed " +
            "to the second.");

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => pacing.Value.ReceiptTick;

    // A stop starts no claim, and never cuts rows under way: theirs fires DrainBudget after it.
    protected override TimeSpan? StopDrain => DrainBudget;

    protected override Task RunPassAsync(CancellationToken stoppingToken) =>
        new ReceiptRows(this, scopes, log).RunAsync(stoppingToken, Drain);

    protected override void OnPassFailed(Exception exception) => ClaimFailed(log, exception);

    /// <summary>One claim-and-read pass, public so tests drive it rather than race a timer (§12.4).</summary>
    public Task<SendPass> RunOnceAsync(CancellationToken ct) => new ReceiptRows(this, scopes, log).RunAsync(ct, ct);

    /// <summary>One leased text: true when its status, or its horizon, ended it.</summary>
    internal async Task<bool> ReadAsync(IServiceProvider sp, ReceiptWork work, CancellationToken ct)
    {
        TimeSpan giveUpAge = sp.GetRequiredService<IOptions<DeliveryOptions>>().Value.GiveUpAge!.Value;
        DateTimeOffset now = sp.GetRequiredService<TimeProvider>().GetUtcNow();

        // Asked before the provider is, so a text whose provider went away still ends (ADR-294).
        if (ReadsEnded(work, now, giveUpAge))
        {
            bool ended = await CommitAsync(sp, work, (n, at) => n.MarkUnconfirmed(at), ct);

            if (ended)
                Unconfirmed(log, work.NotificationId, work.OrderId, null);

            return ended;
        }

        if (!sp.GetRequiredService<DeliveryChannels>().Sms)
            throw new InvalidOperationException("An accepted text was claimed and no SMS provider is configured.");

        SmsStatus status = await SmsProviders.For(sp, work.FellBack).ReadAsync(work.NotificationId, ct);

        if (status == SmsStatus.Awaited)
        {
            if (!await CommitAsync(sp, work, (n, at) => n.ReadAgainAt(at + PollInterval), ct))
                Outgrown(log, work.NotificationId, work.OrderId, null);

            return false;
        }

        // A failure is the first provider's last word, so the second may send it without a duplicate; a new processor
        // is a new send, so the pair is asked again, and one changed since the intent ends the text here, so that
        // both sends name the one entry they were decided under (ADR-120, ADR-296).
        if (status == SmsStatus.Failed && SmsProviders.FallsBack(sp, work.FellBack) &&
            work.CustomerId is { } customer &&
            await ConsentChecks.StateAsync(sp, customer, work.TemplateKey, ConsentVocabulary.Sms, ct) is
            { OptedIn: true } consent && consent.Version == work.ConsentEntryId)
        {
            if (await CommitAsync(sp, work, (n, at) => n.FallBack(at), ct))
                HandedOn(log, work.NotificationId, work.OrderId, null);
            else
                Outgrown(log, work.NotificationId, work.OrderId, null);

            return false;
        }

        NotificationStatus end = status == SmsStatus.Delivered
            ? NotificationStatus.Delivered
            : NotificationStatus.Undeliverable;

        bool moved = await CommitAsync(
            sp,
            work,
            (n, at) => end == NotificationStatus.Delivered ? n.MarkDelivered(at) : n.MarkNotDelivered(at),
            ct);

        if (moved)
            Ended(log, work.NotificationId, work.OrderId, end, null);
        else
            Outgrown(log, work.NotificationId, work.OrderId, null);

        return moved;
    }

    // An erasure empties the parameters, and with them the instant a proposal's provider was told: its reads end at
    // once, since the protocol document allows none later than ReadAfterExpiry past that instant (ADR-418).
    private static bool ReadsEnded(ReceiptWork work, DateTimeOffset now, TimeSpan giveUpAge)
    {
        if (work is { TemplateKey: TemplateKeys.OrderPriceProposed, Parameters: "" })
            return true;

        DateTimeOffset? answerBy = SendRules.AnswerBy(work.TemplateKey, work.Parameters);

        return now >= SendRules.GiveUpAt(work.CreatedAt, giveUpAge, answerBy) + ReadAfterExpiry;
    }

    // The type picks the line, never whether the row backs off.
    private void Fault(ReceiptWork work, Exception ex)
    {
        switch (ex)
        {
            case SmsUnavailableException { Cause: SmsFault.Transient } provider:
                Unavailable(log, work.NotificationId, work.OrderId, provider.Cause, ex);
                break;
            case SmsUnavailableException provider:
                Refused(log, work.NotificationId, work.OrderId, provider.Cause, ex);
                break;
            default:
                PassFailed(log, work.NotificationId, work.OrderId, ex);
                break;
        }
    }

    /// <summary>The read pass's steps for <see cref="ClaimPass{TWork, TClaims, TState}"/>.</summary>
    private sealed class ReceiptRows(SmsReceiptWorker worker, IServiceScopeFactory scopes, ILogger log)
        : ClaimPass<ReceiptWork, ReceiptClaims, IReadOnlyList<string>>(scopes)
    {
        // An open breaker claims none of its provider's texts, so they keep their next read (§9.7); past the break a
        // read probes.
        protected override IReadOnlyList<string> Begin(IServiceProvider claimScope) =>
            claimScope.GetRequiredService<SmsBreaker>().Parked((lane, until) => Parked(log, lane, until, null));

        protected override Task<IReadOnlyList<ReceiptWork>> ClaimAsync(
            ReceiptClaims claims,
            IReadOnlyList<string> state,
            CancellationToken rows) => claims.ClaimAsync(state, rows);

        // A child of the intake that wrote the row, so the read joins the order's trace (§9.4).
        protected override Activity? StartSpan(ReceiptWork work)
        {
            Activity? span = new StagedTrace(work.TraceParent, work.TraceState).StartClaimed("sms status read");
            span?.SetTag("notifications.notification.id", work.NotificationId);

            return span;
        }

        protected override Task<bool> SendAsync(
            IServiceProvider row,
            ReceiptClaims claims,
            IReadOnlyList<string> state,
            ReceiptWork work,
            CancellationToken ct) => worker.ReadAsync(row, work, ct);

        protected override Task<bool> BackOffAsync(ReceiptClaims claims, ReceiptWork work, CancellationToken ct) =>
            claims.BackOffAsync(work.NotificationId, work.LockedUntil, ct);

        protected override void LogFault(ReceiptWork work, Exception exception) => worker.Fault(work, exception);

        protected override void LogOutgrown(ReceiptWork work) => Outgrown(log, work.NotificationId, work.OrderId, null);

        protected override void LogBackOffFailed(ReceiptWork work, Exception exception) =>
            BackOffFailed(log, work.NotificationId, work.OrderId, exception);
    }

    private static Task<bool> CommitAsync(
        IServiceProvider sp,
        ReceiptWork work,
        Func<Notification, DateTimeOffset, bool> move,
        CancellationToken ct) =>
        RowCommit.ExecuteAsync(
            sp,
            async inner => await sp.GetRequiredService<INotificationRepository>().GetAsync(work.NotificationId, inner),
            (notification, now, _) => Task.FromResult(move(notification, now)),
            ct);
}
