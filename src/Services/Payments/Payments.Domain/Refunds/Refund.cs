using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds.Events;

namespace Payments.Domain.Refunds;

/// <summary>§3.2's money back: one authorisation voided, or one refund of money taken, under its own id.</summary>
/// <remarks>
/// ADR-258: an order may hold several, each an entity of its payment's aggregate and no root (§2.3 principle 3).
/// A move is guarded by the status and answers whether it was made, as <see cref="PaymentIntent"/>'s do.
/// </remarks>
public sealed class Refund : Entity<RefundId>, IHasDomainEvents
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly List<RefundLine> _lines = [];

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public void ClearDomainEvents() => _domainEvents.Clear();

    private void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public OrderId Order { get; private set; }

    /// <summary>Which of the order's payments it returns (ADR-372).</summary>
    public int Sequence { get; private set; }

    public PaymentIntentId Payment => new(Order, Sequence);

    public RefundKind Kind { get; private set; }
    public RefundStatus Status { get; private set; }
    public string Reference { get; private set; } = "";
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";

    /// <summary>Why it was asked for, an open code: the caller's, or one of <see cref="DeclineReasons"/>.</summary>
    public string Reason { get; private set; } = "";

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>The operator who asked for it; null where the bus or this service did.</summary>
    public Guid? RequestedBy { get; private set; }

    /// <summary>When it succeeded or failed; null until its provider says which.</summary>
    public DateTimeOffset? SettledAt { get; private set; }

    public string? FailureReason { get; private set; }

    /// <summary>Saved before its provider was asked, and not answered yet: it is still to be asked for (ADR-406).
    /// </summary>
    public bool AwaitsAnswer { get; private set; }

    /// <summary>The order's lines it is for, as its sender named them; empty where it is by amount (ADR-361).</summary>
    public IReadOnlyList<RefundLine> Lines => _lines.AsReadOnly();

    private Refund() { }

    /// <summary>An authorisation released on its order's cancellation, which is done when it is recorded.</summary>
    /// <remarks>A payment has one void. The first attempt's is keyed by the order's id, which no caller may take
    /// (ADR-258); every other payment's by one nobody could have taken (ADR-372).</remarks>
    /// <param name="reason">Why it was released, as <see cref="PaymentIntent.Cancel"/> has it.</param>
    public static Refund Voided(
        PaymentIntent authorised,
        DateTimeOffset now,
        string reason = DeclineReasons.OrderCancelled)
    {
        if (authorised.Status != PaymentIntentStatus.Authorised || authorised.Reference is null)
            throw new DomainException("Only an authorised payment can be refunded.");

        Refund refund = new()
        {
            Id = authorised.Sequence == 0 ? new RefundId(authorised.Order.Value) : RefundId.New(),
            Order = authorised.Order,
            Sequence = authorised.Sequence,
            Kind = RefundKind.Void,
            Status = RefundStatus.Succeeded,
            Reference = authorised.Reference,
            Amount = authorised.Amount,
            Currency = authorised.Currency,
            Reason = reason,
            RequestedAt = now,
            SettledAt = now
        };
        refund.Raise(
            new PaymentRefundedDomainEvent(
                refund.Order,
                refund.Id,
                authorised.Channel,
                refund.Reference,
                refund.Amount,
                refund.Currency,
                now,
                Sequence: refund.Sequence));
        return refund;
    }

    /// <summary>A refund its provider is asked for, accepted until the provider's answer settles it.</summary>
    /// <remarks>ADR-258: it raises nothing, since <c>PaymentRefunded</c> says money went back.</remarks>
    /// <param name="awaitsAnswer">Whether it is saved first and asked for by a unit after (ADR-406).</param>
    public static Refund Requested(
        RefundId id,
        PaymentIntentId payment,
        string reference,
        decimal amount,
        string currency,
        string reason,
        DateTimeOffset now,
        IReadOnlyList<RefundLine>? lines = null,
        bool awaitsAnswer = false,
        Guid? requestedBy = null)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("A refund names the provider's payment.");

        // Nothing is allowed: a one-step channel may take a total of nothing, and its return is still recorded.
        if (amount < 0m)
            throw new DomainException("A refund returns no less than nothing.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A refund needs a reason.");

        Refund refund = new()
        {
            Id = id,
            Order = payment.Order,
            Sequence = payment.Sequence,
            Kind = RefundKind.Refund,
            Status = RefundStatus.Accepted,
            Reference = reference,
            Amount = amount,
            Currency = currency,
            Reason = reason,
            RequestedAt = now,
            RequestedBy = requestedBy,
            AwaitsAnswer = awaitsAnswer
        };
        refund._lines.AddRange(lines ?? []);
        return refund;
    }

    /// <summary>The provider answered, so it is not asked again, whatever it said (ADR-406).</summary>
    public void Answered() => AwaitsAnswer = false;

    /// <summary>The money went back; said once, whoever reports it, with this refund's id and amount.</summary>
    /// <param name="channel">Its payment's, which the intent keeps and this row does not.</param>
    /// <param name="endedAttempt">Its payment's <see cref="PaymentIntent.EndedAttempt"/>.</param>
    public bool Succeed(string channel, DateTimeOffset now, int? endedAttempt = null)
    {
        if (Status != RefundStatus.Accepted)
            return false;

        Status = RefundStatus.Succeeded;
        SettledAt = now;
        Answered();
        Raise(
            new PaymentRefundedDomainEvent(
                Order,
                Id,
                channel,
                Reference,
                Amount,
                Currency,
                now,
                _lines.Count == 0 ? null : [.. _lines],
                Sequence,
                endedAttempt));
        return true;
    }

    /// <summary>The provider refused it for good, which is for a person (ADR-258).</summary>
    /// <param name="endedAttempt">Its payment's <see cref="PaymentIntent.EndedAttempt"/>.</param>
    public bool Fail(string reason, DateTimeOffset now, int? endedAttempt = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A failed refund needs a reason.");

        if (Status != RefundStatus.Accepted)
            return false;

        Status = RefundStatus.Failed;
        SettledAt = now;
        Answered();
        FailureReason = reason;
        Raise(new PaymentRefundFailedDomainEvent(Order, Id, reason, now, Sequence, endedAttempt));
        return true;
    }

    /// <summary>What may still be refunded: what was captured, less every refund that has not failed.</summary>
    /// <remarks>ADR-258: an accepted refund is money on its way; a void returned nothing that was taken.</remarks>
    public static decimal Refundable(PaymentIntent intent, IEnumerable<Refund> refunds)
    {
        if (intent is not { Status: PaymentIntentStatus.Captured, CapturedAmount: { } left })
            return 0m;

        foreach (Refund refund in refunds)
        {
            if (refund is { Kind: RefundKind.Refund, Status: not RefundStatus.Failed } && refund.Payment == intent.Id)
                left -= refund.Amount;
        }

        return left;
    }
}
