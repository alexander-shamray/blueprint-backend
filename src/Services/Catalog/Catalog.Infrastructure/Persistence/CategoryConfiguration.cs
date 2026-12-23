using Catalog.Domain.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Infrastructure.Persistence;

/// <summary>§7.2's pattern: configuration in a class, never in attributes on the domain type.</summary>
internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories", "catalog");
        builder.HasKey(c => c.Id);

        builder
            .Property(c => c.Id)
            .HasConversion(id => id.Value, value => new CategoryId(value))
            .ValueGeneratedNever();

        builder
            .Property(c => c.Name)
            .HasMaxLength(Category.MaxNameLength);

        builder
            .Property(c => c.Parent)
            .HasColumnName("ParentId")
            .HasConversion(id => id!.Value.Value, value => new CategoryId(value));

        // No cascade: a category is never removed, and SQL Server refuses a cascade on a self-reference anyway.
        builder
            .HasOne<Category>()
            .WithMany()
            .HasForeignKey(c => c.Parent)
            .OnDelete(DeleteBehavior.NoAction);

        // Unfiltered, so two roots of one name collide as two siblings do; the recursive read seeks its children here.
        builder
            .HasIndex(c => new { c.Parent, c.Name })
            .IsUnique()
            .HasFilter(null);

        builder
            .HasMany(c => c.Localisations)
            .WithOne()
            .HasForeignKey("CategoryId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder
            .Navigation(c => c.Localisations)
            .HasField("_localisations")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(c => c.Version).IsRowVersion();

        builder.Ignore(c => c.DomainEvents);
    }
}
