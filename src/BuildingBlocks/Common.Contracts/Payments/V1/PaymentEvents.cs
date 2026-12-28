namespace Common.Contracts.Payments.V1;

/// <summary>The saga confirms the order on it, passing <see cref="Reference"/> on (§9.6).</summary>
/// <remarks>
/// ADR-271: with <see cref="OnDelivery"/> nothing is held, and <see cref="Amount"/> is what is due on delivery.
/// Absent from a message of the version before, whose every authorisation was a hold.
/// </remarks>
public sealed record PaymentAuthorised : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required string Reference { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public bool OnDelivery { get; init; }
}

/// <summary><see cref="Reason"/> is an open code for a human, never branched on or a dimension (ADR-049).</summary>
public sealed record PaymentDeclined : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required string Reason { get; init; }
}

/// <summary>A supplement was authorised, so the amendment it pays for may be applied (ADR-372).</summary>
/// <remarks>
/// Apart from <see cref="PaymentAuthorised"/>, which its consumers read as a fact about the order. With
/// <see cref="OnDelivery"/> nothing is held, as there (ADR-271).
/// </remarks>
public sealed record SupplementaryPaymentAuthorised : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>As <see cref="AuthoriseSupplementaryPayment.Sequence"/>, which it answers.</summary>
    public required int Sequence { get; init; }

    public required string Reference { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required bool OnDelivery { get; init; }
}

/// <summary>A supplement will not be paid; the order's first payment stands (ADR-372).</summary>
/// <remarks><see cref="Reason"/> is an open code for a human, as <see cref="PaymentDeclined.Reason"/> is.</remarks>
public sealed record SupplementaryPaymentDeclined : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>As <see cref="AuthoriseSupplementaryPayment.Sequence"/>, which it answers.</summary>
    public required int Sequence { get; init; }

    public required string Reason { get; init; }
}

/// <summary>A payment waits on its customer, who reads what to do from Payments' own action read (ADR-248).</summary>
/// <remarks>The kind and the expiry alone: the action's value lets its bearer pay (ADR-235).</remarks>
public sealed record PaymentActionRequired : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary><c>redirect</c> or <c>display</c>, the provider protocol's two kinds.</summary>
    public required string Kind { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>As <see cref="PaymentCaptured.Sequence"/>.</summary>
    public int? Sequence { get; init; }

    /// <summary>Which attempt at the order's first payment waits; absent for attempt 1.</summary>
    public int? Attempt { get; init; }
}

/// <summary>An ended attempt holds nothing, and money found for it later goes back (ADR-413).</summary>
public sealed record PaymentAttemptEnded : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>As <see cref="EndPaymentAttempt.Attempt"/>, which it answers.</summary>
    public required int Attempt { get; init; }
}

/// <summary>A provider reported a payment that its order's cancellation (ADR-241), or its proposal's end (ADR-372),
/// had already ended.</summary>
/// <remarks>ADR-241: Ordering consumes it and raises a review; no workflow is waiting on it.</remarks>
public sealed record PaymentReportedAfterCancellation : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required string Reference { get; init; }
}

/// <summary>Money was taken: from a hold (ADR-257), on delivery (ADR-271) or in one step (ADR-387).</summary>
/// <remarks>
/// <see cref="Amount"/> is what was taken, which may be less than what was authorised. <see cref="Channel"/> is
/// absent from a message of the version before (ADR-361).
/// </remarks>
public sealed record PaymentCaptured : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required string Reference { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The name this deployment gives the payment channel the money came by.</summary>
    public string? Channel { get; init; }

    /// <summary>Which supplement of the order it is; absent for the order's first payment (ADR-372).</summary>
    public int? Sequence { get; init; }

    /// <summary>How much of <see cref="Amount"/> goes back at once, by a refund whose own
    /// <see cref="PaymentRefunded"/>, or <see cref="PaymentRefundFailed"/>, follows; absent where none is asked
    /// for (ADR-399, ADR-406).</summary>
    public decimal? Returning { get; init; }
}

/// <summary>A capture was refused for good; Ordering consumes it and raises a review (ADR-257).</summary>
/// <remarks>
/// <see cref="Reason"/> is an open code for a human, as <see cref="PaymentDeclined.Reason"/> is. ADR-271: money
/// due on delivery and not collected is one too, beside a <see cref="PaymentCaptured"/> where a part was.
/// </remarks>
public sealed record PaymentCaptureFailed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required string Reason { get; init; }

    /// <summary>As <see cref="PaymentCaptured.Sequence"/>.</summary>
    public int? Sequence { get; init; }
}

/// <summary>A refund was refused for good; Ordering consumes it and raises a review (ADR-258).</summary>
/// <remarks><see cref="Reason"/> is an open code for a human, as <see cref="PaymentDeclined.Reason"/> is.</remarks>
public sealed record PaymentRefundFailed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid RefundId { get; init; }

    public required string Reason { get; init; }

    /// <summary>As <see cref="PaymentCaptured.Sequence"/>.</summary>
    public int? Sequence { get; init; }

    /// <summary>The attempt at the order's first payment that was ended, whose money this is; absent for a refund of
    /// the order's own payment (ADR-415).</summary>
    public int? EndedAttempt { get; init; }
}

/// <summary>Published because Notifications consumes it, and §3.2 closes in both directions.</summary>
/// <remarks>
/// ADR-258: once for each refund that succeeded and for an order's void, with that one's amount.
/// <see cref="RefundId"/> is absent from a message of the version before, which made one refund an order.
/// </remarks>
public sealed record PaymentRefunded : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required string Reference { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public Guid? RefundId { get; init; }

    /// <summary>As <see cref="PaymentCaptured.Channel"/>, and absent as that is (ADR-361).</summary>
    public string? Channel { get; init; }

    /// <summary>The lines its sender said it is for, which Payments held to no order; absent, it is by amount
    /// (ADR-361).</summary>
    public IReadOnlyList<RefundedLine>? Lines { get; init; }

    /// <summary>As <see cref="PaymentCaptured.Sequence"/>.</summary>
    public int? Sequence { get; init; }

    /// <summary>As <see cref="PaymentRefundFailed.EndedAttempt"/>, so its amount is no part of what the order got
    /// back.</summary>
    public int? EndedAttempt { get; init; }
}
