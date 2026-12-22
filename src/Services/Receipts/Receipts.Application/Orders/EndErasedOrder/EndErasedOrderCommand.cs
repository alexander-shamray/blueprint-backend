using Common.Application;

namespace Receipts.Application.Orders.EndErasedOrder;

/// <summary>Takes the customer off one order packed for a subject Receipts had already erased (ADR-097).</summary>
public sealed record EndErasedOrderCommand(Guid OrderId, Guid CustomerId) : ICommand<Result>;
