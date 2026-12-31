namespace Ordering.Application.Fulfilment;

/// <summary>One order's fulfilment as its decisions read it: §9.6's saga instance with no bus in it.</summary>
public sealed record OrderFulfilment
{
    public required Guid OrderId { get; init; }

    public required FulfilmentStage Stage { get; init; }

    /// <summary>When <see cref="Stage"/> was entered; null on an instance an older release wrote.</summary>
    public DateTimeOffset? StageEnteredAt { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public decimal Total { get; init; }

    /// <summary>What a payment is asked for (ADR-315); null on an instance an older release started.</summary>
    public decimal? AuthorisationAmount { get; init; }

    public string? Currency { get; init; }

    /// <summary>Set on entry to <see cref="FulfilmentStage.Compensating"/>, read by its two stock exits.</summary>
    public string? CancelReason { get; init; }

    /// <summary>A verdict is owed; a timeout ends the wait, not this obligation (ADR-025).</summary>
    public bool PaymentVerdictOutstanding { get; init; }

    /// <summary>The stock half has come to rest, released or given up on (ADR-025).</summary>
    public bool StockReleaseSettled { get; init; }

    /// <summary>A <c>StockReleased</c> arrived in a stage that sent no <c>ReleaseStock</c>; never cleared.</summary>
    public bool CancellationObserved { get; init; }

    /// <summary>When the order's prices stop being held; null where they never do.</summary>
    public DateTimeOffset? PriceHeldUntil { get; init; }

    /// <summary>The latest a hold or a proposal may run to.</summary>
    public DateTimeOffset? PriceLimit { get; init; }

    /// <summary>The attempt at the order's first payment that is under way (ADR-413).</summary>
    public int PaymentAttempt { get; init; } = 1;

    /// <summary>The order was asked about its price, so the next expiry is the wait for its answer.</summary>
    public bool PriceCheckPending { get; init; }

    /// <summary>The instant the payment wait now ends at, which an expiry has to have been armed for.</summary>
    public DateTimeOffset? PaymentWaitEndsAt { get; init; }

    /// <summary>As <see cref="PaymentWaitEndsAt"/>, for the end of the attempt.</summary>
    public DateTimeOffset? PaymentEndWaitEndsAt { get; init; }

    /// <summary>As <see cref="PaymentWaitEndsAt"/>, for the order's new price.</summary>
    public DateTimeOffset? PriceWaitEndsAt { get; init; }
}

/// <summary>Where a fulfilment rests.</summary>
/// <remarks>The names are what the saga's row stores, so renaming one loses the orders in progress (§9.6).</remarks>
public enum FulfilmentStage
{
    /// <summary>Not started: the order was placed and nothing has been asked of anybody.</summary>
    Initial,
    AwaitingStock,
    AwaitingPayment,
    EndingPayment,
    AwaitingPrice,
    AwaitingConfirmation,
    Confirmed,
    Compensating
}
