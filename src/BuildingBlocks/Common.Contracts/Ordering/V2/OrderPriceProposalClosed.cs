namespace Common.Contracts.Ordering.V2;

/// <summary>An <see cref="OrderPriceProposed"/> ended, accepted or not.</summary>
/// <remarks>The <see cref="OrderRepriced"/> that applies an accepted one is published beside it.</remarks>
public sealed record OrderPriceProposalClosed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid ProposalId { get; init; }

    /// <summary>One of <see cref="PriceProposalOutcomes"/>, a set that may grow.</summary>
    public required string Outcome { get; init; }
}

/// <summary>The wire codes for <see cref="OrderPriceProposalClosed.Outcome"/>.</summary>
public static class PriceProposalOutcomes
{
    public const string Accepted = "accepted";

    public const string Declined = "declined";

    /// <summary>Its time ran out, and the order is cancelled for it.</summary>
    public const string Unanswered = "unanswered";

    /// <summary>The order was cancelled for another reason while it was open.</summary>
    public const string Cancelled = "cancelled";
}
