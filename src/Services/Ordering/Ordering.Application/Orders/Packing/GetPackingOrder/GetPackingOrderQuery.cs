using Common.Application;

namespace Ordering.Application.Orders.Packing.GetPackingOrder;

/// <summary>One confirmed order as its packer sees it, or null for any other (ADR-330).</summary>
public sealed record GetPackingOrderQuery(Guid OrderId) : IQuery<PackingOrder?>;
