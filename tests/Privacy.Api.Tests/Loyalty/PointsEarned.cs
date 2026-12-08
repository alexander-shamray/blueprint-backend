using Common.Contracts;

namespace Loyalty.Contracts.V1;

/// <summary>A contract an outside service owns, in the namespace ADR-278 derives from its account.</summary>
public sealed record PointsEarned : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }
}
