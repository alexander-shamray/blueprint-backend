namespace Common.Contracts.Privacy.V1;

/// <summary>Every holder of a customer's personal data erases it (§11.7).</summary>
/// <remarks>The subject's id and no other fact about the subject (ADR-092).</remarks>
public sealed record PersonalDataDeleteRequested : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid RequestId { get; init; }

    public required Guid SubjectId { get; init; }
}

/// <summary>Every holder of a worker's personal data erases it, or says until when the law has it keep what it
/// may not (ADR-276).</summary>
/// <remarks>The subject's id and no other fact about the subject (ADR-092).</remarks>
public sealed record WorkerPersonalDataDeleteRequested : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid RequestId { get; init; }

    public required Guid SubjectId { get; init; }
}

/// <summary>Privacy closed an erasure request; <c>OccurredAt</c> is the close, on Privacy's clock (ADR-139).</summary>
/// <remarks>The request's id and nothing about the subject, whose id the close replaced with its hash
/// (ADR-092).</remarks>
public sealed record PersonalDataDeleteClosed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid RequestId { get; init; }
}
