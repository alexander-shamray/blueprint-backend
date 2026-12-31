using MassTransit;
using Ordering.Application.Fulfilment;

namespace Ordering.Infrastructure.Messaging;

/// <summary>§9.6's saga instance: the fields its transitions need, and <c>StartedAt</c> for §13.6's alert.</summary>
public sealed class OrderFulfilmentState : SagaStateMachineInstance
{
    /// <summary>Always the order's id, since §9.6 correlates every event by <c>OrderId</c>.</summary>
    public Guid CorrelationId { get; set; }

    public string CurrentState { get; set; } = null!;

    /// <summary>The same value as <see cref="CorrelationId"/>, taken from <c>OrderPlaced</c>.</summary>
    public Guid OrderId { get; set; }

    // No CustomerId, and its absence is load-bearing (ADR-028): no command this machine sends carries a subject.
    public decimal Total { get; set; }

    /// <summary>What <c>AuthorisePayment</c> asks for, each line at its upper bound beside the charges (ADR-315,
    /// ADR-339).</summary>
    /// <remarks>Null on an instance an older release started, which asks for <see cref="Total"/>, its amount then.
    /// </remarks>
    public decimal? AuthorisationAmount { get; set; }

    public string Currency { get; set; } = null!;

    public DateTimeOffset StartedAt { get; set; }

    /// <summary>When the instance entered <see cref="CurrentState"/>; null on an instance an older release
    /// wrote.</summary>
    /// <remarks>Nullable because §7.4's expand step ships it before every writer sets it, and no default is true
    /// (§9.6).</remarks>
    public DateTimeOffset? StateEnteredAt { get; set; }

    /// <summary>Set on entry to <c>Compensating</c>, read by its two stock exits.</summary>
    public string CancelReason { get; set; } = null!;

    /// <summary>A verdict is owed; a timeout ends the wait, not this obligation.</summary>
    /// <remarks>Stored: <c>Compensating</c> is reached several ways and cannot derive it (§9.6, ADR-025).</remarks>
    public bool PaymentVerdictOutstanding { get; set; }

    /// <summary>The stock half has come to rest, released or given up on.</summary>
    /// <remarks>Read with <see cref="PaymentVerdictOutstanding"/>, never alone (ADR-025).</remarks>
    public bool StockReleaseSettled { get; set; }

    /// <summary>A <c>StockReleased</c> arrived in a state that sent no <c>ReleaseStock</c>; never cleared.</summary>
    /// <remarks>Narrows the window before the saga's own cancellation lands; it does not close it (§9.6).</remarks>
    public bool CancellationObserved { get; set; }

    /// <summary>When the order's prices stop being held, moved by each extension; null where they never do.</summary>
    /// <remarks>Null on an instance an older release started too, which waits as it always did (§9.6).</remarks>
    public DateTimeOffset? PriceHeldUntil { get; set; }

    /// <summary>The latest a hold or a proposal may run to; null as <see cref="PriceHeldUntil"/> is.</summary>
    public DateTimeOffset? PriceLimit { get; set; }

    /// <summary>The attempt at the order's first payment that is under way (ADR-413).</summary>
    public int PaymentAttempt { get; set; } = 1;

    /// <summary>The order was asked about its price, by <c>CheckHeldPrices</c> or <c>ExpirePriceWait</c>, so the next
    /// expiry is the wait for its answer.</summary>
    public bool PriceCheckPending { get; set; }

    /// <summary>The instant the payment wait now ends at, which an expiry's <c>ArmedFor</c> has to equal.</summary>
    public DateTimeOffset? PaymentWaitEndsAt { get; set; }

    /// <summary>As <see cref="PaymentWaitEndsAt"/>, for the wait until Payments has ended the attempt.</summary>
    public DateTimeOffset? PaymentEndWaitEndsAt { get; set; }

    /// <summary>As <see cref="PaymentWaitEndsAt"/>, for the wait until the order has its new price.</summary>
    public DateTimeOffset? PriceWaitEndsAt { get; set; }

    // One token per schedule. ADR-021's scheduler cannot cancel, but MassTransit discards a scheduled message
    // whose token no longer matches, so a stale timeout reaches no transition (§9.6).
    public Guid? StockTimeoutTokenId { get; set; }

    public Guid? PaymentTimeoutTokenId { get; set; }

    public Guid? PaymentEndTimeoutTokenId { get; set; }

    public Guid? PriceTimeoutTokenId { get; set; }

    public Guid? ConfirmationTimeoutTokenId { get; set; }

    public Guid? DespatchTimeoutTokenId { get; set; }

    public Guid? ReleaseTimeoutTokenId { get; set; }

    /// <summary>The row as the decisions read it; the tokens stay behind, being the scheduler's.</summary>
    internal OrderFulfilment Read() => new()
    {
        OrderId = OrderId,
        Stage = Enum.Parse<FulfilmentStage>(CurrentState),
        StageEnteredAt = StateEnteredAt,
        StartedAt = StartedAt,
        Total = Total,
        AuthorisationAmount = AuthorisationAmount,
        Currency = Currency,
        CancelReason = CancelReason,
        PaymentVerdictOutstanding = PaymentVerdictOutstanding,
        StockReleaseSettled = StockReleaseSettled,
        CancellationObserved = CancellationObserved,
        PriceHeldUntil = PriceHeldUntil,
        PriceLimit = PriceLimit,
        PaymentAttempt = PaymentAttempt,
        PriceCheckPending = PriceCheckPending,
        PaymentWaitEndsAt = PaymentWaitEndsAt,
        PaymentEndWaitEndsAt = PaymentEndWaitEndsAt,
        PriceWaitEndsAt = PriceWaitEndsAt
    };

    /// <summary>All that <see cref="Read"/> reads but <see cref="CurrentState"/>, which the machine's own transition
    /// writes.</summary>
    internal void Write(OrderFulfilment order)
    {
        OrderId = order.OrderId;
        StateEnteredAt = order.StageEnteredAt;
        StartedAt = order.StartedAt;
        Total = order.Total;
        AuthorisationAmount = order.AuthorisationAmount;
        Currency = order.Currency!;
        CancelReason = order.CancelReason!;
        PaymentVerdictOutstanding = order.PaymentVerdictOutstanding;
        StockReleaseSettled = order.StockReleaseSettled;
        CancellationObserved = order.CancellationObserved;
        PriceHeldUntil = order.PriceHeldUntil;
        PriceLimit = order.PriceLimit;
        PaymentAttempt = order.PaymentAttempt;
        PriceCheckPending = order.PriceCheckPending;
        PaymentWaitEndsAt = order.PaymentWaitEndsAt;
        PaymentEndWaitEndsAt = order.PaymentEndWaitEndsAt;
        PriceWaitEndsAt = order.PriceWaitEndsAt;
    }
}
