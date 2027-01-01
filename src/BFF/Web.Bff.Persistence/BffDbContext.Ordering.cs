// Removed with: Ordering
using Microsoft.EntityFrameworkCore;

namespace Web.Bff.Persistence;

// ADR-051's projection, whose tables go with the orders they hold (ADR-456).
public sealed partial class BffDbContext
{
    /// <summary>One row per order the projection has heard of.</summary>
    public DbSet<OrderRow> Orders => Set<OrderRow>();

    /// <summary>The lines each order was placed with.</summary>
    public DbSet<OrderLineRow> OrderLines => Set<OrderLineRow>();

    /// <summary>Each refund of an order, which the order's refunded amount is the sum of (ADR-258).</summary>
    public DbSet<OrderRefundRow> OrderRefunds => Set<OrderRefundRow>();

    /// <summary>Each amendment put to an order's customer (ADR-335).</summary>
    public DbSet<OrderProposalRow> OrderProposals => Set<OrderProposalRow>();

    /// <summary>Each new price put to an order's customer (ADR-416).</summary>
    public DbSet<OrderPriceProposalRow> OrderPriceProposals => Set<OrderPriceProposalRow>();

    /// <summary>The product names Catalog published.</summary>
    public DbSet<ProductRow> Products => Set<ProductRow>();

    /// <summary>Each product's name per locale (ADR-305).</summary>
    public DbSet<ProductNameRow> ProductNames => Set<ProductNameRow>();

    /// <summary>The ids of orders deleted for an erased customer, which a customer-less event is checked
    /// against.</summary>
    public DbSet<ErasedOrderRow> ErasedOrders => Set<ErasedOrderRow>();
}
