using Exchange.Application.Journal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class KnownProductRowConfiguration : IEntityTypeConfiguration<KnownProductRow>
{
    public void Configure(EntityTypeBuilder<KnownProductRow> builder)
    {
        builder.ToTable("KnownProducts", "exchange");
        builder.HasKey(p => p.ExternalId);
        builder.Property(p => p.ExternalId).HasMaxLength(JournalKey.MaxLength).UseCollation(Collations.Ordinal);

        // A sale names its products by the platform's own ids (ADR-370).
        builder.HasIndex(p => p.ProductId);
    }
}
