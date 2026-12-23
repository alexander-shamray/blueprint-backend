using Common.Application;

namespace Receipts.Application.Orders.GetReceipts;

/// <summary>The receipts of one order, for its own customer or for staff who may read any (ADR-366).</summary>
/// <param name="AnyCustomer">The caller holds the admin permission, which the endpoint reads.</param>
public sealed record GetReceiptsQuery(Guid OrderId, bool AnyCustomer) : IQuery<OrderReceiptsView?>;
