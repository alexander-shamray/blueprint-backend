using Common.Domain;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>The lines of an order, a related entity on <see cref="OrderConfiguration"/>'s argument (§7.2).</summary>
/// <remarks>No <c>DbSet</c> and an internal factory: a line is reached only through <see cref="Order"/>.</remarks>
internal sealed class OrderLineConfiguration : IEntityTypeConfiguration<OrderLine>
{
    public void Configure(EntityTypeBuilder<OrderLine> builder)
    {
        builder.ToTable("OrderLines", "ordering");
        builder.HasKey(l => l.Id);

        builder
            .Property(l => l.Id)
            .HasConversion(id => id.Value, value => new OrderLineId(value))
            .ValueGeneratedNever();

        builder
            .Property(l => l.ProductId)
            .HasConversion(id => id.Value, value => new ProductId(value));

        builder.Property(l => l.Quantity).HasQuantityPrecision();

        // Nullable: a line older than the column, or one the release beside this inserts, is bounded by what was
        // ordered (ADR-315, ADR-319).
        builder
            .Property<decimal?>("_upperBound")
            .HasColumnName("UpperBound")
            .HasPrecision(QuantityColumn.Precision, UnitsOfMeasure.MaxDecimalPlaces);
        builder.Ignore(l => l.UpperBound);

        // Nullable: written by a line's first amendment, so a null is a line that still holds what was ordered.
        builder
            .Property<decimal?>("_orderedQuantity")
            .HasColumnName("OrderedQuantity")
            .HasPrecision(QuantityColumn.Precision, UnitsOfMeasure.MaxDecimalPlaces);
        builder.Ignore(l => l.OrderedQuantity);

        // No foreign key: a line goes only with its order, and the aggregate alone writes this (ADR-334).
        builder
            .Property(l => l.Replaces)
            .HasColumnName("ReplacesLineId")
            .HasConversion(id => id!.Value.Value, value => new OrderLineId(value));

        // Nullable: a line older than the column, or one Inventory has not answered for, says no location (ADR-358).
        builder
            .Property(l => l.Location)
            .HasColumnName("LocationId")
            .HasConversion(id => id!.Value.Value, value => new LocationId(value));

        // Defaulted: a line older than the column was packed from nothing anybody said (ADR-359).
        builder.Property(l => l.Batches).HasJsonList();

        // The piece every line older than the column is, as Catalog's own column defaults (ADR-268, ADR-311).
        builder
            .Property(l => l.Unit)
            .HasMaxLength(3)
            .HasDefaultValue(UnitsOfMeasure.Piece);

        // Value object mapped as a complex type — columns on the same table,
        // no identity, exactly matching the domain semantics (§7.2).
        builder.ComplexProperty(
            l => l.UnitPrice,
            price =>
            {
                price
                    .Property(m => m.Amount)
                    .HasColumnName("UnitPriceAmount")
                    .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);
                price.Property(m => m.Currency).HasColumnName("UnitPriceCurrency").HasMaxLength(3);
            });

        // Nullable or defaulted, so a line older than the columns, or one the release beside this inserts, bears no
        // tax and may have no name (ADR-337).
        builder.Property(l => l.ProductName).HasMaxLength(Persistence.ProductName.MaxLength);
        builder
            .Property<string?>("_taxCategory")
            .HasColumnName("TaxCategory")
            .HasMaxLength(TaxRate.CategoryMaxLength);
        builder
            .Property<decimal>("_taxRate")
            .HasColumnName("TaxRate")
            .HasPrecision(TaxRate.DecimalPlaces + 1, TaxRate.DecimalPlaces)
            .HasDefaultValue(0m);
        builder
            .Property<decimal>("_taxAmount")
            .HasColumnName("TaxAmount")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale)
            .HasDefaultValue(0m);
        // Defaulted likewise: such a line was given no discount (ADR-339).
        builder.Property(l => l.Discounts).HasJsonList();
        builder
            .Property<decimal>("_discountAmount")
            .HasColumnName("DiscountAmount")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale)
            .HasDefaultValue(0m);
        builder.Ignore(l => l.DiscountAmount);

        builder.Ignore(l => l.Tax);
        builder.Ignore(l => l.TaxAmount);

        // Derived on read, not stored.
        builder.Ignore(l => l.LineTotal);
        builder.Ignore(l => l.UpperAmount);

        // The repository's Include seeks by the order, so the foreign key is the index that matters.
        builder.HasIndex("OrderId");
    }
}
