using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>What an order costs beside its lines, reached only through <see cref="Order"/> (ADR-339).</summary>
internal sealed class OrderChargeConfiguration : IEntityTypeConfiguration<OrderCharge>
{
    /// <summary>A shadow property, as the lines' key to their order is.</summary>
    public const string OrderKey = "OrderId";

    public void Configure(EntityTypeBuilder<OrderCharge> builder)
    {
        builder.ToTable("OrderCharges", "ordering");

        builder.Property<OrderId>(OrderKey).HasConversion(id => id.Value, value => new OrderId(value));
        builder
            .Property(c => c.Id)
            .HasColumnName("Kind")
            .HasConversion(kind => kind.Value, value => ChargeKind.Of(value))
            .HasMaxLength(OpenCode.MaxLength)
            .ValueGeneratedNever();
        builder.HasKey(OrderKey, nameof(OrderCharge.Id));

        builder.ComplexProperty(
            c => c.Amount,
            amount =>
            {
                amount
                    .Property(m => m.Amount)
                    .HasColumnName("Amount")
                    .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);
                amount.Property(m => m.Currency).HasColumnName("Currency").HasMaxLength(3);
            });

        builder.Property(c => c.Discounts).HasGrantedDiscounts();
        builder
            .Property<decimal>("_discountAmount")
            .HasColumnName("DiscountAmount")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);
        builder.Ignore(c => c.DiscountAmount);

        builder
            .Property<string?>("_taxCategory")
            .HasColumnName("TaxCategory")
            .HasMaxLength(TaxRate.CategoryMaxLength);
        builder
            .Property<decimal>("_taxRate")
            .HasColumnName("TaxRate")
            .HasPrecision(TaxRate.DecimalPlaces + 1, TaxRate.DecimalPlaces);
        builder
            .Property<decimal>("_taxAmount")
            .HasColumnName("TaxAmount")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);
        builder.Ignore(c => c.Tax);
        builder.Ignore(c => c.TaxAmount);
    }
}
