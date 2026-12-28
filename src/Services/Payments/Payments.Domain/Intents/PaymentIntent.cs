using Common.Domain;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;

namespace Payments.Domain.Intents;

/// <summary>§3.2's payment of an order, its first or a supplement (ADR-372), with at most one verdict.</summary>
/// <remarks>
/// Every move is guarded by the status and answers whether it was made, so the second report of an outcome
/// changes nothing and raises nothing (ADR-235).
/// </remarks>
public sealed class PaymentIntent : AggregateRoot<PaymentIntentId>
{
    /// <summary>How long after its attempt's end a Start may still land at the provider.</summary>
    /// <remarks>After the end none begins but to be undone (ADR-253), and one begun before is over within
    /// <c>ProviderHop.TotalRequestTimeout</c>, which this is well above.</remarks>
    public static readonly TimeSpan StartInFlight = TimeSpan.FromMinutes(1);

    public OrderId Order { get; private set; }

    /// <summary>Zero for the order's first payment and below it for a later attempt; a supplement's is the number
    /// Ordering gave it (ADR-372).</summary>
    public int Sequence { get; private set; }

    public PaymentIntentStatus Status { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";

    /// <summary>The channel the payment was opened on, which every later call for it goes to.</summary>
    public string Channel { get; private set; } = "";
    public string? Reference { get; private set; }
    public string? DeclineReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the provider is next asked about this payment; null once nothing is left to learn.</summary>
    public DateTimeOffset? NextCheckAt { get; private set; }

    /// <summary>What was done with the hold or the money Start answered with; null where that is not known.</summary>
    /// <remarks>ADR-241: its provider may still report that hold or that money, which is then nothing new.</remarks>
    public UndoneStart? UndoneStart { get; private set; }

    /// <summary>When money paid after the cancellation was reported, which is done once (ADR-252).</summary>
    public DateTimeOffset? PaidAfterCancellationReportedAt { get; private set; }

    /// <summary>When that money was recorded as back with its payer (ADR-255).</summary>
    public DateTimeOffset? PaidAfterCancellationReturnedAt { get; private set; }

    /// <summary>What was taken of the authorised amount, once the intent is captured (ADR-257).</summary>
    public decimal? CapturedAmount { get; private set; }

    public DateTimeOffset? CapturedAt { get; private set; }

    /// <summary>When a capture was refused for good, which is reported once and not asked again (ADR-257).</summary>
    public DateTimeOffset? CaptureFailedAt { get; private set; }

    public string? CaptureFailureReason { get; private set; }

    /// <summary>The key an amendment's refund id is derived from, which no caller is shown (ADR-325).</summary>
    public Guid RefundIdKey { get; private set; }

    /// <summary>Cancelled so that the next attempt may take a new amount; the order goes on.</summary>
    public bool IsEndedAttempt =>
        Status == PaymentIntentStatus.Cancelled && DeclineReason == DeclineReasons.Repriced;

    /// <summary>The attempt that ended, which a return of its money names; null for every other payment.</summary>
    /// <remarks>ADR-416: read from the payment, since a refund's reason is not always the end of its attempt.</remarks>
    public int? EndedAttempt => IsEndedAttempt ? Id.Attempt : null;

    /// <summary>When an ended attempt was said to have ended, which is done once; null while it is not.</summary>
    public DateTimeOffset? EndSaidAt { get; private set; }

    /// <summary>An ended attempt whose end was said, so the next may open while this one is still checked.</summary>
    public bool IsSettledAttempt => EndSaidAt is not null;

    /// <summary>Money was reported after the cancellation and its return is not recorded.</summary>
    public bool OwesReturn =>
        Status == PaymentIntentStatus.Cancelled &&
        PaidAfterCancellationReportedAt is not null &&
        PaidAfterCancellationReturnedAt is null;

    // Three columns rather than an owned type, so an intent with no action has no dependent to materialise.
    private string? ActionKind { get; set; }
    private string? ActionValue { get; set; }
    private DateTimeOffset? ActionExpiresAt { get; set; }

    /// <summary>What the customer is asked to do, while the intent is pending and the provider asked for it.</summary>
    public PaymentAction? Action =>
        ActionKind is null ? null : new PaymentAction(ActionKind, ActionValue!, ActionExpiresAt!.Value);

    // EF Core materialisation only (§5.4): the key is two columns, and the identity is made of them.
    private PaymentIntent(OrderId order, int sequence)
    {
        Id = new PaymentIntentId(order, sequence);
        Order = order;
        Sequence = sequence;
    }

    private PaymentIntent(
        PaymentIntentId id,
        PaymentIntentStatus status,
        decimal amount,
        string currency,
        string channel,
        DateTimeOffset now)
        : this(id.Order, id.Sequence)
    {
        if (string.IsNullOrWhiteSpace(channel))
            throw new DomainException("A payment intent names its channel.");

        Channel = channel;
        Status = status;
        Amount = amount;
        Currency = currency;
        CreatedAt = now;
        NextCheckAt = now;

        // 122 bits from the platform's cryptographic generator, so no caller can work the key out.
        RefundIdKey = Guid.NewGuid();
    }

    /// <summary>The intent as it is committed before its provider is asked.</summary>
    public static PaymentIntent Open(
        PaymentIntentId id,
        decimal amount,
        string currency,
        string channel,
        DateTimeOffset now) =>
        new(id, PaymentIntentStatus.Pending, amount, currency, channel, now);

    public static PaymentIntent Authorised(
        PaymentIntentId id,
        decimal amount,
        string currency,
        string channel,
        string reference,
        DateTimeOffset now)
    {
        PaymentIntent intent = Open(id, amount, currency, channel, now);
        intent.Authorise(reference, now);
        return intent;
    }

    /// <summary>A decline with no provider behind it, which is ADR-049's for a cancelled order.</summary>
    public static PaymentIntent Declined(
        PaymentIntentId id,
        decimal amount,
        string currency,
        string channel,
        string reason,
        DateTimeOffset now)
    {
        PaymentIntent intent = Open(id, amount, currency, channel, now);
        intent.Decline(reason, now);
        return intent;
    }

    /// <summary>The end of an attempt Payments had not opened: there is no provider to ask.</summary>
    public static PaymentIntent NeverOpened(
        PaymentIntentId id,
        decimal amount,
        string currency,
        string channel,
        DateTimeOffset now)
    {
        RefuseSupplement(id);
        PaymentIntent intent = Open(id, amount, currency, channel, now);
        intent.Reprice();
        intent.NextCheckAt = null;
        intent.SayAttemptEnded(now);
        return intent;
    }

    /// <summary>Keeps what the provider asks of the customer, and says so; the intent stays pending.</summary>
    /// <remarks>The event carries the kind and the expiry, never the value, which is a bearer's (ADR-235).</remarks>
    public bool RequireAction(string reference, PaymentAction action, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("A payment awaiting its customer needs the provider's reference.");

        if (Status != PaymentIntentStatus.Pending || Reference is not null)
            return false;

        Reference = reference;
        ActionKind = action.Kind;
        ActionValue = action.Value;
        ActionExpiresAt = action.ExpiresAt;
        Raise(new PaymentActionRequiredDomainEvent(Order, action.Kind, action.ExpiresAt, now, Sequence));
        return true;
    }

    public bool Authorise(string reference, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("An authorisation needs the provider's reference.");

        if (Status != PaymentIntentStatus.Pending)
            return false;

        Status = PaymentIntentStatus.Authorised;
        Reference = reference;
        NextCheckAt = null;
        ClearAction();
        Raise(new PaymentAuthorisedDomainEvent(Order, reference, Amount, Currency, now, Sequence: Sequence));
        return true;
    }

    public bool Decline(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A decline needs a reason.");

        if (Status != PaymentIntentStatus.Pending)
            return false;

        Status = PaymentIntentStatus.Declined;
        DeclineReason = reason;
        NextCheckAt = null;
        ClearAction();
        Raise(new PaymentDeclinedDomainEvent(Order, reason, now, Sequence));
        return true;
    }

    /// <summary>The order goes ahead with nothing held: its money is collected on delivery (ADR-271).</summary>
    /// <remarks>ADR-252's check ends here, since no provider holds a payment to ask about.</remarks>
    public bool ConfirmOnDelivery(string reference, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("A payment collected on delivery needs a reference to be reported by.");

        if (Status != PaymentIntentStatus.Pending)
            return false;

        Status = PaymentIntentStatus.OnDelivery;
        Reference = reference;
        NextCheckAt = null;
        Raise(
            new PaymentAuthorisedDomainEvent(Order, reference, Amount, Currency, now, OnDelivery: true, Sequence));
        return true;
    }

    /// <summary>Money was collected on delivery, up to the amount opened; less than is due is for a person.</summary>
    /// <remarks>
    /// ADR-271, ADR-323: the amount is the fact either way. A shortfall is the rest of the capture failing, and
    /// money taken for a cancelled order is what ADR-241 reports; an earlier refusal stands in the way of neither.
    /// </remarks>
    public bool Collect(decimal amount, decimal due, bool orderCancelled, DateTimeOffset now)
    {
        if (amount < 0m || amount > Amount)
            throw new DomainException("A collection takes no less than nothing and no more than was opened.");

        if (due < 0m || due > Amount)
            throw new DomainException("What is due on delivery is no less than nothing and no more than was opened.");

        if (Status != PaymentIntentStatus.OnDelivery)
            return false;

        Take(amount, now);

        if (orderCancelled)
            Raise(new PaymentReportedAfterCancellationDomainEvent(Order, Reference!, now));
        else if (amount < due)
            FailCapture(DeclineReasons.CollectedShort, now);

        return true;
    }

    /// <summary>The authorised money was taken: all of it, or the lower amount the order came to.</summary>
    /// <remarks>ADR-257: only from <see cref="PaymentIntentStatus.Authorised"/>, whoever says so, this service's own
    /// capture or its provider's report; a capture refused earlier does not stand in the way of the fact.</remarks>
    /// <param name="returning">How much of it a refund saved with the capture gives back (ADR-399).</param>
    public bool Capture(decimal amount, DateTimeOffset now, decimal returning = 0m)
    {
        if (amount < 0m || amount > Amount)
            throw new DomainException("A capture takes no less than nothing and no more than was authorised.");

        if (returning < 0m || returning > amount)
            throw new DomainException("A capture gives back no less than nothing and no more than it takes.");

        if (Status != PaymentIntentStatus.Authorised)
            return false;

        Take(amount, now, returning);
        return true;
    }

    /// <summary>The provider took the whole amount in one step: its verdict and its capture (ADR-387).</summary>
    public bool TakeInOneStep(string reference, DateTimeOffset now)
    {
        if (!Authorise(reference, now))
            return false;

        Take(Amount, now);
        return true;
    }

    /// <summary>A capture was refused for good; the intent stays where it was and a person decides (ADR-257).</summary>
    /// <remarks>
    /// Once (ADR-257): the capture's key would replay the refusal, so a later trigger asks nobody. ADR-271: a
    /// payment refused on delivery is the same failure, and a second attempt's refusal adds nothing to it.
    /// </remarks>
    public bool RecordCaptureFailure(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A failed capture needs a reason.");

        if (Status is not (PaymentIntentStatus.Authorised or PaymentIntentStatus.OnDelivery) ||
            CaptureFailedAt is not null)
        {
            return false;
        }

        FailCapture(reason, now);
        return true;
    }

    /// <summary>A refund of this payment was only accepted, so its provider is asked about it (ADR-258).</summary>
    /// <remarks>Only where the money was taken; a pending or cancelled intent's check is ADR-252's.</remarks>
    public bool AwaitRefund(DateTimeOffset now)
    {
        if (Status is not (PaymentIntentStatus.Captured or PaymentIntentStatus.Unreturned) || NextCheckAt is not null)
            return false;

        NextCheckAt = now;
        return true;
    }

    /// <summary>The money taken in one step went back after all: declined, as if it had at once (ADR-258).</summary>
    /// <remarks>Raises nothing (ADR-246): the saga's wait has lapsed or will, and a late decline faults.</remarks>
    public bool RecordOneStepReturn()
    {
        if (Status != PaymentIntentStatus.Unreturned)
            return false;

        Status = PaymentIntentStatus.Declined;
        DeclineReason = DeclineReasons.OneStepUnsupported;
        NextCheckAt = null;
        return true;
    }

    /// <summary>The payment was ended while it waited, the verdict its saga or its proposal waits on.</summary>
    /// <param name="reason">The order's cancellation, or a supplement's proposal having closed (ADR-372).</param>
    public bool Cancel(DateTimeOffset now, string reason = DeclineReasons.OrderCancelled)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A cancelled payment needs a reason.");

        if (Status != PaymentIntentStatus.Pending)
            return false;

        Status = PaymentIntentStatus.Cancelled;
        DeclineReason = reason;

        // The check stays owed: the customer may still pay a payment the provider holds (ADR-235), and a Start
        // that recorded no answer may have opened one all the same (ADR-253).
        ClearAction();
        Raise(new PaymentDeclinedDomainEvent(Order, reason, now, Sequence));
        return true;
    }

    /// <summary>Ends a waiting attempt, so that the next may take a new amount. It declines nothing.</summary>
    /// <param name="settled">Whether its provider's payment is voided, so there is a reference; where there is none,
    /// the end is said later.</param>
    public bool EndAttempt(DateTimeOffset now, bool settled)
    {
        RefuseSupplement(Id);
        if (Status != PaymentIntentStatus.Pending)
            return false;

        if (settled != (Reference is not null))
            throw new DomainException("An attempt is ended as settled exactly where its provider's payment is known.");

        // The check stays owed, as Cancel's does (ADR-235, ADR-253).
        Reprice();
        if (settled)
            SayAttemptEnded(now);
        else
            NextCheckAt = now + StartInFlight; // The first that can say the end, however far they had backed off.

        return true;
    }

    /// <summary>An ended attempt's provider turned out to hold nothing, which is said once.</summary>
    /// <remarks>The check stays owed, as a cancelled payment's does: money may still turn up (ADR-253).</remarks>
    public bool SettleEndedAttempt(DateTimeOffset now)
    {
        if (!IsEndedAttempt || IsSettledAttempt)
            return false;

        SayAttemptEnded(now);
        return true;
    }

    /// <summary>The provider's payment that was undone after the cancellation, so it is not undone twice.</summary>
    public bool RecordSettledReference(string reference, DateTimeOffset now, UndoneStart? undone = null)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("A settled payment needs the provider's reference.");

        if (Status != PaymentIntentStatus.Cancelled || Reference is not null)
            return false;

        Reference = reference;
        UndoneStart = undone;
        NextCheckAt = null;
        SettleEndedAttempt(now);
        return true;
    }

    /// <summary>A provider reported this payment authorised or taken after its order's cancellation ended it.</summary>
    /// <remarks>
    /// ADR-241: the event is for a person, through Ordering, and an ended attempt raises none (ADR-413). ADR-255: a
    /// check is owed at once, since the reconciliation loop is what returns the money.
    /// </remarks>
    public bool ReportPaidAfterCancellation(DateTimeOffset now)
    {
        if (Status != PaymentIntentStatus.Cancelled || Reference is null || PaidAfterCancellationReportedAt is not null)
            return false;

        NextCheckAt = now;
        PaidAfterCancellationReportedAt = now;
        if (!IsEndedAttempt)
            Raise(new PaymentReportedAfterCancellationDomainEvent(Order, Reference, now));

        return true;
    }

    /// <summary>A payment whose reference was never recorded was found taken after it ended.</summary>
    /// <remarks>ADR-417: with the reference kept, the money goes back as any late payment's does.</remarks>
    public bool FindTakenAfterCancellation(string reference, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("A payment found taken needs the provider's reference.");

        if (Status != PaymentIntentStatus.Cancelled || Reference is not null)
            return false;

        Reference = reference;
        return ReportPaidAfterCancellation(now);
    }

    /// <summary>The money reported after the cancellation went back, which ends the checks (ADR-255).</summary>
    /// <remarks>An ended attempt whose end waited on that money says it here (ADR-417).</remarks>
    public bool RecordReturnAfterCancellation(DateTimeOffset now)
    {
        if (!OwesReturn)
            return false;

        PaidAfterCancellationReturnedAt = now;
        NextCheckAt = null;
        SettleEndedAttempt(now);
        return true;
    }

    /// <summary>Says the end of an attempt whose money a person returned and recorded in the row.</summary>
    /// <remarks>ADR-417: the end waited on that money, and a row written by hand raises nothing.</remarks>
    public bool SettleReturnedAttempt(DateTimeOffset now)
    {
        if (PaidAfterCancellationReturnedAt is null || !SettleEndedAttempt(now))
            return false;

        NextCheckAt = null;
        return true;
    }

    /// <summary>A provider reported taking a payment whose authorisation its order's cancellation voided.</summary>
    /// <remarks>ADR-245: the void left the intent authorised, so the caller knows the order's cancellation.</remarks>
    public bool ReportCapturedAfterVoid(DateTimeOffset now)
    {
        if (Status != PaymentIntentStatus.Authorised)
            return false;

        Raise(new PaymentReportedAfterCancellationDomainEvent(Order, Reference!, now));
        return true;
    }

    /// <summary>Ends the checks of a payment nothing more will be learnt about.</summary>
    public bool StopChecking()
    {
        // An end still unsaid is what the check is owed for.
        if (NextCheckAt is null || (IsEndedAttempt && !IsSettledAttempt))
            return false;

        NextCheckAt = null;
        return true;
    }

    private void Take(decimal amount, DateTimeOffset now, decimal returning = 0m)
    {
        Status = PaymentIntentStatus.Captured;
        CapturedAmount = amount;
        CapturedAt = now;
        Raise(new PaymentCapturedDomainEvent(Order, Channel, Reference!, amount, Currency, now, Sequence, returning));
    }

    private void FailCapture(string reason, DateTimeOffset now)
    {
        CaptureFailedAt = now;
        CaptureFailureReason = reason;
        Raise(new PaymentCaptureFailedDomainEvent(Order, reason, now, Sequence));
    }

    private static void RefuseSupplement(PaymentIntentId id)
    {
        if (id.IsSupplement)
            throw new DomainException("Only the order's first payment is attempted again.");
    }

    private void Reprice()
    {
        Status = PaymentIntentStatus.Cancelled;
        DeclineReason = DeclineReasons.Repriced;
        ClearAction();
    }

    private void SayAttemptEnded(DateTimeOffset now)
    {
        EndSaidAt = now;
        Raise(new PaymentAttemptEndedDomainEvent(Order, Id.Attempt, now));
    }

    private void ClearAction()
    {
        ActionKind = null;
        ActionValue = null;
        ActionExpiresAt = null;
    }
}
