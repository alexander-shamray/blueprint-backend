using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Orders;

/// <summary>An accepted proposal's supplement, as Ordering's events gave it (ADR-372).</summary>
/// <param name="Amount">Null where its proposal's end arrived before its acceptance (§9.4).</param>
/// <param name="AppliedRevision">The amendment it paid for; null until that is applied.</param>
public sealed record PaymentSupplement(
    int Sequence,
    decimal? Amount,
    string? Currency,
    DateTimeOffset? ClosedAt,
    int? AppliedRevision = null);

public sealed record PaymentOrderRecord(
    OrderId OrderId,
    Guid? CustomerId,
    decimal? TotalAmount,
    string? Currency,
    DateTimeOffset? PlacedAt,
    DateTimeOffset? CancelledAt,
    decimal? AuthorisationAmount = null,
    int? Revision = null,
    DateTimeOffset? DispatchedAt = null)
{
    /// <summary>How long after its attempt's end a Start may still land at the provider.</summary>
    /// <remarks>After the end none begins but to be undone (ADR-253), and one begun before is over within
    /// <c>ProviderHop.TotalRequestTimeout</c>, which this is well above. So a provider that then holds nothing will
    /// hold nothing.</remarks>
    public static readonly TimeSpan StartInFlight = TimeSpan.FromMinutes(1);

    /// <summary>What <c>AuthorisePayment</c> must ask for: the stored authorisation amount, or the total on a record
    /// older than it (ADR-315).</summary>
    public decimal? AmountToAuthorise => AuthorisationAmount ?? TotalAmount;

    public bool IsPlaced => PlacedAt is not null;
    public bool IsCancelled => CancelledAt is not null;
    public bool IsDispatched => DispatchedAt is not null;

    public IReadOnlyList<PaymentSupplement> Supplements { get; init; } = [];

    /// <summary>The attempt at the first payment that the record's amounts are for.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>The highest attempt ended, and when; null while none has.</summary>
    public int? EndedAttempt { get; init; }

    public DateTimeOffset? AttemptEndedAt { get; init; }

    /// <summary>Whether <see cref="StartInFlight"/> has passed since the attempt ended.</summary>
    public bool NoStartInFlight(DateTimeOffset now) =>
        AttemptEndedAt is { } ended && now - ended >= StartInFlight;

    /// <summary>The first payment, named by <see cref="PaymentIntentId.First"/> of attempt 1, is the current
    /// attempt's; any other payment is itself.</summary>
    public PaymentIntentId Current(PaymentIntentId payment) =>
        payment.Sequence == 0 ? PaymentIntentId.First(OrderId, Attempt) : payment;

    public PaymentSupplement? SupplementOf(PaymentIntentId payment) =>
        payment.IsSupplement ? Supplements.FirstOrDefault(s => s.Sequence == payment.Sequence) : null;

    /// <summary>Why a payment is no longer wanted, one of <see cref="DeclineReasons"/>: its order was cancelled, its
    /// attempt ended or its proposal closed unapplied; null while it is wanted (ADR-372).</summary>
    public string? EndedBecause(PaymentIntentId payment) =>
        IsCancelled ? DeclineReasons.OrderCancelled
        : !payment.IsSupplement && payment.Attempt <= EndedAttempt ? DeclineReasons.Repriced
        : SupplementOf(payment)?.ClosedAt is not null ? DeclineReasons.ProposalClosed
        : null;

    /// <summary>Whether a payment is for what the order now is: a supplement not yet applied, or whose proposal
    /// closed, has no part of the total (ADR-372).</summary>
    public bool Counts(PaymentIntentId payment) =>
        EndedBecause(payment) is null &&
        (!payment.IsSupplement || SupplementOf(payment)?.AppliedRevision is not null);
}
