using Common.Application;

namespace Payments.Application.Orders.RecordOrderDispatched;

/// <summary>Records that an order's goods have left, before its payments are captured for it (ADR-373).</summary>
public sealed record RecordOrderDispatchedCommand(Guid OrderId, DateTimeOffset DispatchedAt) : ICommand<Result>;
