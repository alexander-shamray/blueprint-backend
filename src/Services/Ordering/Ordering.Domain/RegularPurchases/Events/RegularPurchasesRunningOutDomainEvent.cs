using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Domain.RegularPurchases.Events;

/// <summary>Something a customer buys regularly is newly running out; it says that and not what (ADR-364).</summary>
/// <param name="ErasedUnder">The erasure requests the customer was already under (ADR-099).</param>
public sealed record RegularPurchasesRunningOutDomainEvent(
    Guid ReminderId,
    CustomerId CustomerId,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt) : IDomainEvent;
