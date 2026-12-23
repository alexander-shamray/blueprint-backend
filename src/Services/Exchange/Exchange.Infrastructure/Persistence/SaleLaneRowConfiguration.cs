using Exchange.Application.Journal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class SaleLaneRowConfiguration : IEntityTypeConfiguration<SaleLaneRow>
{
    public void Configure(EntityTypeBuilder<SaleLaneRow> builder)
    {
        builder.ToTable("SaleLanes", "exchange");
        builder.HasKey(l => l.LocationId);
        builder.Property(l => l.LocationId).ValueGeneratedNever();

        // As wide as Inventory's own column, and as every key this service journals.
        builder.Property(l => l.Code).HasMaxLength(JournalKey.MaxLength);
    }
}
