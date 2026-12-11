using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence;

internal sealed class ExpirySweepConfiguration : IEntityTypeConfiguration<ExpirySweep>
{
    public void Configure(EntityTypeBuilder<ExpirySweep> builder)
    {
        // One row, so no second could be read as the sweep's place.
        builder.ToTable("ExpirySweeps", "inventory", t => t.HasCheckConstraint("CK_ExpirySweeps_Id", "[Id] = 1"));
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.SweptThrough).IsRequired();
    }
}
