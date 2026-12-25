using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Notifications.Infrastructure.Persistence;

/// <summary>Notifications' own column on §11.7's shared audit table: whether the row's subject has a key
/// (ADR-390).</summary>
internal sealed class SubjectKeyedConfiguration : IEntityTypeConfiguration<PersonalDataErasure>
{
    public const string SubjectKeyed = "SubjectKeyed";

    public void Configure(EntityTypeBuilder<PersonalDataErasure> builder)
    {
        // The default is what a release without the column writes, so a row it adds is still tried by its hash.
        builder.Property<bool>(SubjectKeyed).HasDefaultValue(false);

        // The rows with no key, which every check tries; no row written since is in it.
        builder.HasIndex([nameof(PersonalDataErasure.ClosedAt)], "IX_PersonalDataErasures_Unkeyed")
            .IncludeProperties(nameof(PersonalDataErasure.SubjectHash))
            .HasFilter("[SubjectKeyed] = 0");
    }
}
