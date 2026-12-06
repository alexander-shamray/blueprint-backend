using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds.Events;

namespace Payments.Domain.Refunds;

/// <summary>§3.2's money back: one authorisation voided, or one refund of money taken, under its own id.</summary>
/// <remarks>
/// ADR-258: an order may hold several, and each is an entity of its payment's aggregate and no root, since what is
/// refundable is a rule over the intent and its refunds together (§2.3 principle 3). Every move is guarded by the
/// status and answers whether it was made, as <see cref="PaymentIntent"/>'s moves do (ADR-235).
/// </remarks>
public sealed class Refund : Entity<RefundId>, IHasDomainEvents
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public void ClearDomainEvents() => _domainEvents.Clear();

    private void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public OrderId Order { get; private set; }
    public RefundKind Kind { get; private set; }
    public RefundStatus Status { get; private set; }
    public string Reference { get; private set; } = "";
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";

    /// <summary>Why it was asked for, an open code: the caller's, or one of <see cref="DeclineReasons"/>.</summary>
    public string Reason { get; private set; } = "";

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>When it succeeded or failed; null while the provider has only taken it.</summary>
    public DateTimeOffset? SettledAt { get; private set; }

    public string? FailureReason { get; private set; }

    private Refund() { }

    /// <summary>An authorisation released on its order's cancellation, which is done when it is recorded.</summary>
    /// <remarks>ADR-258: keyed by the order's id, the key its row always had; an order has one void.</remarks>
    public static Refund Voided(PaymentIntent authorised, DateTimeOffset now)
    {
        if (authorised.Status != PaymentIntentStatus.Authorised || authorised.Reference is null)
            throw new DomainException("Only an authorised payment can be refunded.");

        Refund refund = new()
        {
            Id = new RefundId(authorised.Id.Value),
            Order = authorised.Id,
            Kind = RefundKind.Void,
            Status = RefundStatus.Succeeded,
            Reference = authorised.Reference,
            Amount = authorised.Amount,
            Currency = authorised.Currency,
            Reason = DeclineReasons.OrderCancelled,
            RequestedAt = now,
            SettledAt = now
        };
        refund.Raise(
            new PaymentRefundedDomainEvent(
                refund.Order,
                refund.Id,
                refund.Reference,
                refund.Amount,
                refund.Currency,
                now));
        return refund;
    }

    /// <summary>A refund its provider is asked for, accepted until the provider's answer settles it.</summary>
    /// <remarks>ADR-258: it raises nothing, since <c>PaymentRefunded</c> says money went back.</remarks>
    public static Refund Requested(
        RefundId id,
        OrderId order,
        string reference,
        decimal amount,
        string currency,
        string reason,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("A refund names the provider's payment.");

        // Nothing is allowed: a one-step channel may take a total of nothing, and its return is still recorded.
        if (amount < 0m)
            throw new DomainException("A refund returns no less than nothing.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A refund needs a reason.");

        return new Refund
        {
            Id = id,
            Order = order,
            Kind = RefundKind.Refund,
            Status = RefundStatus.Accepted,
            Reference = reference,
            Amount = amount,
            Currency = currency,
            Reason = reason,
            RequestedAt = now
        };
    }

    /// <summary>The money went back; said once, whoever reports it, with this refund's id and amount.</summary>
    public bool Succeed(DateTimeOffset now)
    {
        if (Status != RefundStatus.Accepted)
            return false;

        Status = RefundStatus.Succeeded;
        SettledAt = now;
        Raise(new PaymentRefundedDomainEvent(Order, Id, Reference, Amount, Currency, now));
        return true;
    }

    /// <summary>The provider refused it for good, which is for a person (ADR-258).</summary>
    public bool Fail(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A failed refund needs a reason.");

        if (Status != RefundStatus.Accepted)
            return false;

        Status = RefundStatus.Failed;
        SettledAt = now;
        FailureReason = reason;
        Raise(new PaymentRefundFailedDomainEvent(Order, Id, reason, now));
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
            if (refund is { Kind: RefundKind.Refund, Status: not RefundStatus.Failed })
                left -= refund.Amount;
        }

        return left;
    }
}
