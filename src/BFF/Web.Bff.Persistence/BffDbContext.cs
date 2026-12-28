using Common.Domain;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Web.Bff.Persistence;

/// <summary>ADR-051's projection schema, which the migrator applies and the host's SQL reads and writes.</summary>
public sealed class BffDbContext(DbContextOptions<BffDbContext> options) : DbContext(options)
{
    /// <summary>One row per order the projection has heard of.</summary>
    public DbSet<OrderRow> Orders => Set<OrderRow>();

    /// <summary>The lines each order was placed with.</summary>
    public DbSet<OrderLineRow> OrderLines => Set<OrderLineRow>();

    /// <summary>Each refund of an order, which the order's refunded amount is the sum of (ADR-258).</summary>
    public DbSet<OrderRefundRow> OrderRefunds => Set<OrderRefundRow>();

    /// <summary>Each amendment put to an order's customer (ADR-335).</summary>
    public DbSet<OrderProposalRow> OrderProposals => Set<OrderProposalRow>();

    /// <summary>Each new price put to an order's customer (ADR-415).</summary>
    public DbSet<OrderPriceProposalRow> OrderPriceProposals => Set<OrderPriceProposalRow>();

    /// <summary>The product names Catalog published.</summary>
    public DbSet<ProductRow> Products => Set<ProductRow>();

    /// <summary>Each product's name per locale (ADR-305).</summary>
    public DbSet<ProductNameRow> ProductNames => Set<ProductNameRow>();

    /// <summary>§9.5's inbox.</summary>
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    /// <summary>§11.7's audit rows: a hash, a count and two times per request, holding no personal data.</summary>
    public DbSet<PersonalDataErasure> PersonalDataErasures => Set<PersonalDataErasure>();

    /// <summary>The ids of orders deleted for an erased customer, which a customer-less event is checked
    /// against.</summary>
    public DbSet<ErasedOrderRow> ErasedOrders => Set<ErasedOrderRow>();

    /// <summary>The customer's own saved delivery addresses, which the checkout prefills from (ADR-107).</summary>
    public DbSet<SavedAddressRow> SavedAddresses => Set<SavedAddressRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(BffSchema.Name);

        // §7.2 puts mapping in these classes, never in attributes.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BffDbContext).Assembly);

        // The scan reads this assembly alone, so the building block's tables are applied by name (ADR-264).
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration(BffSchema.Name));
        modelBuilder.ApplyConfiguration(new PersonalDataErasureConfiguration(BffSchema.Name));
    }

    /// <summary>§7.2's global conventions, which govern every row this context maps.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
        configurationBuilder.Properties<string>().HaveMaxLength(400);
        configurationBuilder.Properties<DateTimeOffset>().HaveColumnType("datetimeoffset(7)");
    }
}
