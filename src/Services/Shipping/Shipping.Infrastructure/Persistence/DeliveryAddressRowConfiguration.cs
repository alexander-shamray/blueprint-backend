using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Shipping.Application.Carrier;

namespace Shipping.Infrastructure.Persistence;

internal sealed class DeliveryAddressRowConfiguration : IEntityTypeConfiguration<DeliveryAddressRow>
{
    public void Configure(EntityTypeBuilder<DeliveryAddressRow> builder)
    {
        // Half a pair of coordinates is no place, as Ordering's order holds too (ADR-286, ADR-290).
        builder.ToTable(
            "DeliveryAddresses",
            "shipping",
            table => table.HasCheckConstraint(
                "CK_DeliveryAddresses_Coordinates",
                "([Latitude] IS NULL AND [Longitude] IS NULL) OR " +
                "([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL)"));

        // Keyed by the order, not the shipment: ADR-052's contact row is Ordering's fact about an order.
        builder.HasKey(r => r.OrderId);
        builder.Property(r => r.OrderId).ValueGeneratedNever();

        // The erasure seeks its subject here, so its range lock is the subject's keys and the gap to the next, not
        // every customer's addresses.
        builder.HasIndex(r => r.CustomerId);

        // nvarchar, the default here, so a Kazakh-script address survives.
        builder.Property(r => r.Line1).HasMaxLength(AddressLimits.MaxLineLength).IsRequired();
        builder.Property(r => r.Line2).HasMaxLength(AddressLimits.MaxLineLength);
        builder.Property(r => r.City).HasMaxLength(AddressLimits.MaxCityLength).IsRequired();
        builder.Property(r => r.PostalCode).HasMaxLength(AddressLimits.MaxPostalCodeLength).IsRequired();

        // char(2), not nvarchar(2): two ASCII letters by contract.
        builder
            .Property(r => r.Country)
            .HasMaxLength(AddressLimits.CountryLength)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired();

        // ADR-290's details, each nullable but the flag, which a row read before them holds as false.
        builder.Property(r => r.Apartment).HasMaxLength(AddressLimits.MaxUnitLength);
        builder.Property(r => r.Entrance).HasMaxLength(AddressLimits.MaxUnitLength);
        builder.Property(r => r.Floor).HasMaxLength(AddressLimits.MaxUnitLength);
        builder.Property(r => r.EntryCode).HasMaxLength(AddressLimits.MaxEntryCodeLength);
        builder.Property(r => r.CourierComment).HasMaxLength(AddressLimits.MaxCourierCommentLength);
        builder.Property(r => r.LeaveAtDoor).HasDefaultValue(false);
        builder
            .Property(r => r.Latitude)
            .HasPrecision(AddressLimits.CoordinatePrecision, AddressLimits.CoordinateScale);
        builder
            .Property(r => r.Longitude)
            .HasPrecision(AddressLimits.CoordinatePrecision, AddressLimits.CoordinateScale);
    }
}
