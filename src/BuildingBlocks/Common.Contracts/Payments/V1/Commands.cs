namespace Common.Contracts.Payments.V1;

/// <summary>No subject: whose instrument is charged is Payments' to derive from its own record (ADR-028).</summary>
public sealed record AuthorisePayment(Guid OrderId, decimal Amount, string Currency)
{
    /// <summary>Which attempt at the order's first payment to authorise; absent means 1.</summary>
    public int? Attempt { get; init; }
}

/// <summary>Ends an order's unpaid attempt, so that another may be made at a new amount. No subject, as above
/// (ADR-028).</summary>
public sealed record EndPaymentAttempt(Guid OrderId, int Attempt);

/// <summary>Has the supplement of an accepted amendment paid, beside the order's first payment (ADR-372).</summary>
/// <remarks><see cref="Sequence"/> is one or more, as <c>OrderAmendmentAccepted</c> gave it. No subject, as above
/// (ADR-028).</remarks>
public sealed record AuthoriseSupplementaryPayment(Guid OrderId, int Sequence, decimal Amount, string Currency);

/// <summary>Takes an authorised payment's money where the final amount is not the order's total (ADR-257).</summary>
/// <remarks>At most what was authorised; a lower amount releases the rest. No subject, as above (ADR-028).</remarks>
public sealed record CapturePayment(Guid OrderId, decimal Amount, string Currency);

/// <summary>Returns money a captured payment took, in whole or in part, under the sender's own id (ADR-258).</summary>
/// <remarks>
/// <see cref="RefundId"/> is the refund's identity at the provider too, so the same command sent again is the
/// same refund. <see cref="Reason"/> is an open code. No subject, as above (ADR-028).
/// </remarks>
public sealed record RefundPayment(Guid OrderId, Guid RefundId, decimal Amount, string Currency, string Reason)
{
    /// <summary>The order's lines the money is for, where the sender knows them; absent, it is by amount (ADR-361).
    /// </summary>
    public IReadOnlyList<RefundedLine>? Lines { get; init; }

    /// <summary>Which of the order's payments returns it; absent for the first (ADR-372).</summary>
    public int? Sequence { get; init; }
}

/// <summary>A line of the order by its id, and what of its quantity and its price goes back (ADR-361).</summary>
public sealed record RefundedLine(Guid LineId, decimal Quantity, decimal Amount);
