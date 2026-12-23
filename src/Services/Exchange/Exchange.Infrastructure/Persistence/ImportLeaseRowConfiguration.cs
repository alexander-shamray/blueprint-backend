using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class ImportLeaseRowConfiguration : IEntityTypeConfiguration<ImportLeaseRow>
{
    public void Configure(EntityTypeBuilder<ImportLeaseRow> builder)
    {
        // One row, so no second could be read as another lease.
        builder.ToTable("ImportLeases", "exchange", t => t.HasCheckConstraint("CK_ImportLeases_Id", "[Id] = 1"));
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
    }
}
