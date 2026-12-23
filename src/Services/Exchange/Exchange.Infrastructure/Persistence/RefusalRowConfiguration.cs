using Exchange.Application.Journal;
using Exchange.Domain.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class RefusalRowConfiguration : IEntityTypeConfiguration<RefusalRow>
{
    public void Configure(EntityTypeBuilder<RefusalRow> builder)
    {
        builder.ToTable("Refusals", "exchange");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Flow).HasMaxLength(FlowKey.MaxLength).IsUnicode(false);

        // Ordinal, as an external identifier is (ADR-283).
        builder.Property(r => r.Subject).HasMaxLength(JournalKey.MaxLength).UseCollation(Collations.Ordinal);
        builder.Property(r => r.Batch).HasMaxLength(JournalKey.MaxLength).UseCollation(Collations.Ordinal);
        builder.Property(r => r.Reason).HasMaxLength(JournalEntry.MaxReasonLength);
        builder.Property(r => r.Message).HasMaxLength(JournalEntry.MaxMessageLength);

        builder.HasIndex(r => new { r.Flow, r.Subject, r.Batch }).IsUnique();

        // The journal's keyset, oldest first (§6.5).
        builder.HasIndex(r => new { r.FirstSeenAt, r.Id });
    }
}
