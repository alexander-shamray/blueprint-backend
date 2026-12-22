namespace Common.Contracts.Receipts.V1;

/// <summary>A fiscal receipt an order owed was issued (ADR-357).</summary>
/// <remarks>Neither the fiscal reference nor what verifies it: Receipts alone holds both (ADR-357).</remarks>
public sealed record ReceiptIssued : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid ReceiptId { get; init; }

    /// <summary>One of <see cref="ReceiptKinds"/>.</summary>
    public required string Kind { get; init; }
}

/// <summary>A fiscal receipt an order owes will not be asked for again; Ordering raises a review (ADR-357).</summary>
public sealed record ReceiptFailed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid ReceiptId { get; init; }

    /// <summary>One of <see cref="ReceiptKinds"/>.</summary>
    public required string Kind { get; init; }

    /// <summary>One of <see cref="ReceiptOutcomes"/>.</summary>
    public required string Outcome { get; init; }
}

public static class ReceiptKinds
{
    public const string Sale = "sale";

    public const string Refund = "refund";
}

public static class ReceiptOutcomes
{
    /// <summary>The fiscal channel, or Receipts itself, refused what the receipt says, and would again.</summary>
    public const string Refused = "refused";

    /// <summary>The fiscal channel gave no answer for as long as Receipts asks.</summary>
    public const string Abandoned = "abandoned";
}
