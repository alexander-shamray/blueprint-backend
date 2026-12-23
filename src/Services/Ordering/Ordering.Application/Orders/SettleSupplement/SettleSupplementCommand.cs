using Common.Application;

namespace Ordering.Application.Orders.SettleSupplement;

/// <summary>Payments' verdict on the supplement an accepted proposal waits for (ADR-379).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: a verdict on a proposal that has ended changes nothing (ADR-379).</remarks>
public sealed record SettleSupplementCommand(Guid OrderId, int Sequence, bool Paid) : ICommand<Result>;
