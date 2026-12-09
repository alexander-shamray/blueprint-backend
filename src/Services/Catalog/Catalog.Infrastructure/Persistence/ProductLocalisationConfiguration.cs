using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Infrastructure.Persistence;

/// <summary>A product's localisations, with no <c>DbSet</c>, as its barcodes have none (§7.2).</summary>
internal sealed class ProductLocalisationConfiguration : IEntityTypeConfiguration<ProductLocalisation>
{
    public void Configure(EntityTypeBuilder<ProductLocalisation> builder)
    {
        builder.ToTable("ProductLocalisations", "catalog");

        builder.Property<ProductId>("ProductId");
        builder.HasKey("ProductId", nameof(ProductLocalisation.Locale));

        builder
            .Property(l => l.Locale)
            .HasMaxLength(ProductLocalisation.MaxLocaleLength)
            .ValueGeneratedNever();
        builder
            .Property(l => l.Name)
            .HasMaxLength(PublishProductValidator.MaxNameLength);
        builder
            .Property(l => l.Description)
            .HasMaxLength(Product.MaxDescriptionLength);
    }
}
