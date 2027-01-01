// Removed with: Ordering
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Web.Bff.Persistence.Configurations;

/// <summary>The <c>ProductNames</c> table, configured in a class as §7.2 asks; found by the assembly scan.</summary>
internal sealed class ProductNameRowConfiguration : IEntityTypeConfiguration<ProductNameRow>
{
    public void Configure(EntityTypeBuilder<ProductNameRow> builder)
    {
        builder.ToTable("ProductNames", BffSchema.Name);

        builder.HasKey(n => new { n.ProductId, n.Locale });

        builder.Property(n => n.Locale).HasMaxLength(ProjectionLimits.LocaleMaxLength);
        builder.Property(n => n.Name).HasMaxLength(ProjectionLimits.ProductNameMaxLength);

        // A name is written only beside its product's row, which the same transaction upserts first.
        builder
            .HasOne<ProductRow>()
            .WithMany()
            .HasForeignKey(n => n.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
