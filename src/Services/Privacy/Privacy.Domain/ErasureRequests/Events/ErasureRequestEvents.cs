using Common.Domain;

namespace Privacy.Domain.ErasureRequests.Events;

/// <summary>A request about a customer was raised; §9.3's mapper publishes it as
/// <c>PersonalDataDeleteRequested</c>.</summary>
public sealed record ErasureRequestedDomainEvent(Guid RequestId, Guid SubjectId, DateTimeOffset OccurredAt)
    : IDomainEvent;

/// <summary>A request about a worker was raised; §9.3's mapper publishes it as
/// <c>WorkerPersonalDataDeleteRequested</c>, which no holder of a customer's data consumes (ADR-276).</summary>
public sealed record WorkerErasureRequestedDomainEvent(Guid RequestId, Guid SubjectId, DateTimeOffset OccurredAt)
    : IDomainEvent;

/// <summary>A request closed with every removed holder heard from; §9.3's mapper publishes it as
/// <c>PersonalDataDeleteClosed</c>, which each holder stamps on its audit row (ADR-139).</summary>
public sealed record ErasureRequestClosedDomainEvent(Guid RequestId, DateTimeOffset OccurredAt) : IDomainEvent;
