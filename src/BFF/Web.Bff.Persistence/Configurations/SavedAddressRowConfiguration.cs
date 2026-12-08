using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Web.Bff.Persistence.Configurations;

/// <summary>The <c>SavedAddresses</c> table, configured in a class as §7.2 asks; found by the assembly scan.</summary>
internal sealed class SavedAddressRowConfiguration : IEntityTypeConfiguration<SavedAddressRow>
{
    public void Configure(EntityTypeBuilder<SavedAddressRow> builder)
    {
        builder.ToTable(
            "SavedAddresses",
            BffSchema.Name,
            table => table.HasCheckConstraint(
                "CK_SavedAddresses_Coordinates",
                "([Latitude] IS NULL AND [Longitude] IS NULL) OR " +
                "([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL)"));

        // The customer first, so one range holds their book and an erasure locks it whole (ADR-135, ADR-272).
        builder.HasKey(a => new { a.CustomerId, a.AddressId });
        builder.Property(a => a.CustomerId).ValueGeneratedNever();

        // The default is the id /v1/saved-address names, which a row saved before the column existed is (ADR-272).
        builder.Property(a => a.AddressId).ValueGeneratedNever().HasDefaultValue(Guid.Empty);

        builder.Property(a => a.Line1).HasMaxLength(AddressLimits.Line1MaxLength);
        builder.Property(a => a.Line2).HasMaxLength(AddressLimits.Line2MaxLength);
        builder.Property(a => a.City).HasMaxLength(AddressLimits.CityMaxLength);
        builder.Property(a => a.PostalCode).HasMaxLength(AddressLimits.PostalCodeMaxLength);
        builder.Property(a => a.Country).HasMaxLength(AddressLimits.CountryLength).IsFixedLength();
        builder.Property(a => a.Apartment).HasMaxLength(AddressLimits.UnitMaxLength);
        builder.Property(a => a.Entrance).HasMaxLength(AddressLimits.UnitMaxLength);
        builder.Property(a => a.Floor).HasMaxLength(AddressLimits.UnitMaxLength);
        builder.Property(a => a.EntryCode).HasMaxLength(AddressLimits.EntryCodeMaxLength);
        builder.Property(a => a.CourierComment).HasMaxLength(AddressLimits.CourierCommentMaxLength);
        builder.Property(a => a.LeaveAtDoor).HasDefaultValue(false);

        builder
            .Property(a => a.Latitude)
            .HasPrecision(AddressLimits.CoordinatePrecision, AddressLimits.CoordinateScale);
        builder
            .Property(a => a.Longitude)
            .HasPrecision(AddressLimits.CoordinatePrecision, AddressLimits.CoordinateScale);

        builder.Property(a => a.SavedAt);

        // A row saved before the column existed was saved under no request, which is what the empty list says.
        builder.Property(a => a.ErasedUnder).HasColumnType("nvarchar(max)").HasDefaultValueSql("N'[]'");
    }
}
