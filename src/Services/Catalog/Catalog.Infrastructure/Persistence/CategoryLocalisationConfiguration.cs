using Catalog.Domain.Categories;
using Catalog.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Infrastructure.Persistence;

/// <summary>A category's localisations, with no <c>DbSet</c>, as a product's have none (§7.2).</summary>
internal sealed class CategoryLocalisationConfiguration : IEntityTypeConfiguration<CategoryLocalisation>
{
    public void Configure(EntityTypeBuilder<CategoryLocalisation> builder)
    {
        builder.ToTable("CategoryLocalisations", "catalog");

        builder.Property<CategoryId>("CategoryId");
        builder.HasKey("CategoryId", nameof(CategoryLocalisation.Locale));

        builder
            .Property(l => l.Locale)
            .HasMaxLength(ProductLocalisation.MaxLocaleLength)
            .ValueGeneratedNever();
        builder
            .Property(l => l.Name)
            .HasMaxLength(Category.MaxNameLength);
    }
}
