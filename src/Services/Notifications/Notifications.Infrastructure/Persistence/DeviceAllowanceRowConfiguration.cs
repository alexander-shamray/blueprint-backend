using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Notifications.Infrastructure.Persistence;

internal sealed class DeviceAllowanceRowConfiguration : IEntityTypeConfiguration<DeviceAllowanceRow>
{
    public void Configure(EntityTypeBuilder<DeviceAllowanceRow> builder)
    {
        builder.ToTable("DeviceAllowances", "notifications");

        // One count per subject, naming no installation, so a cleared row stays nobody's (ADR-426).
        builder.HasKey(r => r.SubjectId);
        builder.Property(r => r.SubjectId).ValueGeneratedNever();

        // The retention pass, by when a window began.
        builder.HasIndex(r => r.WindowStartedAt);
    }
}
