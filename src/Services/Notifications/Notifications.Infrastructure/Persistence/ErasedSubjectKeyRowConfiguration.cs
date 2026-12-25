using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Notifications.Infrastructure.Persistence;

internal sealed class ErasedSubjectKeyRowConfiguration : IEntityTypeConfiguration<ErasedSubjectKeyRow>
{
    public void Configure(EntityTypeBuilder<ErasedSubjectKeyRow> builder)
    {
        builder.ToTable("ErasedSubjectKeys", "notifications");

        // SHA-256 as lowercase hex, always 64 characters.
        builder.HasKey(r => r.SubjectKey);
        builder.Property(r => r.SubjectKey).HasMaxLength(64).IsFixedLength().IsUnicode(false);
    }
}
