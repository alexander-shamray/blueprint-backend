using Common.Application;

namespace Ordering.Application.Orders.GetSagaState;

/// <summary>What the fulfilment saga says about one order that is still in flight (§9.6).</summary>
/// <remarks>
/// <see cref="ProcessState"/>, and the names this read had before it, which its clients hold (ADR-277).
/// <c>StartedAt</c> is when the instance began; <c>StateEnteredAt</c> is <c>Since</c>.
/// </remarks>
public sealed record SagaStateView(
    Guid OrderId,
    string CurrentState,
    DateTimeOffset StartedAt,
    DateTimeOffset? StateEnteredAt,
    IReadOnlyList<string> WaitsFor,
    string? CancelReason)
    : ProcessState(OrderFulfilmentProcess.Name, OrderId, CurrentState, StateEnteredAt, WaitsFor);
