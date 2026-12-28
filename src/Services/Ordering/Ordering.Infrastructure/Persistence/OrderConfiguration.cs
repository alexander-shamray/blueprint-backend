using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>§7.2's pattern: configuration in a class, never attributes on the domain type.</summary>
internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        // Half a pair of coordinates is no place, as the BFF's saved address holds too (ADR-286).
        builder.ToTable(
            "Orders",
            "ordering",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_Orders_ShipToCoordinates",
                    "([ShipToLatitude] IS NULL AND [ShipToLongitude] IS NULL) OR " +
                    "([ShipToLatitude] IS NOT NULL AND [ShipToLongitude] IS NOT NULL)");
                // A claim without its time would never lapse, and one without its packer would be nobody's.
                table.HasCheckConstraint(
                    "CK_Orders_PackingClaim",
                    "([PackingClaimedBy] IS NULL AND [PackingClaimedAt] IS NULL) OR " +
                    "([PackingClaimedBy] IS NOT NULL AND [PackingClaimedAt] IS NOT NULL)");
            });
        builder.HasKey(o => o.Id);

        builder
            .Property(o => o.Id)
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();

        builder
            .Property(o => o.CustomerId)
            .HasConversion(id => id.Value, value => new CustomerId(value));

        // §11.4's ownership check and §6.5's history query both filter on it by equality (§7.2).
        builder.HasIndex(o => o.CustomerId);

        // By name, never by number, or inserting a member reinterprets every row (§7.2).
        builder
            .Property(o => o.Status)
            .HasConversion<string>()
            .HasMaxLength(20);

        // By name, as the status is. The default is how a row older than the column, or one the release beside this
        // inserts, is read: no product the customer did not order (ADR-334).
        builder
            .Property(o => o.Substitution)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(SubstitutionPolicy.Refuse);

        // A private field, so EF has to be told it exists; every line is validated against it (§7.2).
        builder
            .Property<string>("_currency")
            .HasColumnName("Currency")
            .HasMaxLength(3);

        // Request ids, which erasure empties with the customer's id. A JSON column rather than a table: nothing
        // queries by them, and the order's events carry them unchanged (ADR-099).
        builder
            .Property(o => o.ErasedUnder)
            .HasConversion(
                ids => JsonSerializer.Serialize(ids, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<Guid>>(json, (JsonSerializerOptions?)null)!,
                new ValueComparer<IReadOnlyList<Guid>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, id) => HashCode.Combine(h, id)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)")
            .HasDefaultValueSql("N'[]'");

        // The amendments applied, a JSON column for ErasedUnder's reason: only the order reads them (ADR-319). The
        // defaults are for a row the release beside this inserts, which no amendment has reached.
        builder
            .Property(o => o.Amendments)
            .HasConversion(
                ids => JsonSerializer.Serialize(ids, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<Guid>>(json, (JsonSerializerOptions?)null)!,
                new ValueComparer<IReadOnlyList<Guid>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, id) => HashCode.Combine(h, id)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)")
            .HasDefaultValueSql("N'[]'");
        builder.Property(o => o.Revision).HasDefaultValue(0);

        builder.ComplexProperty(
            o => o.ShippingAddress,
            address =>
            {
                address.Property(a => a.Line1).HasColumnName("ShipToLine1").HasMaxLength(200);
                address.Property(a => a.Line2).HasColumnName("ShipToLine2").HasMaxLength(200);
                address.Property(a => a.City).HasColumnName("ShipToCity").HasMaxLength(100);
                address.Property(a => a.PostalCode).HasColumnName("ShipToPostalCode").HasMaxLength(20);
                address.Property(a => a.Country).HasColumnName("ShipToCountry").HasMaxLength(2);

                // Columns of the address and not a table, read, replaced and erased with it (ADR-272, ADR-286).
                address.ComplexProperty(
                    a => a.Details,
                    details =>
                    {
                        details
                            .Property(d => d.Apartment)
                            .HasColumnName("ShipToApartment")
                            .HasMaxLength(DeliveryDetails.UnitMaxLength);
                        details
                            .Property(d => d.Entrance)
                            .HasColumnName("ShipToEntrance")
                            .HasMaxLength(DeliveryDetails.UnitMaxLength);
                        details
                            .Property(d => d.Floor)
                            .HasColumnName("ShipToFloor")
                            .HasMaxLength(DeliveryDetails.UnitMaxLength);
                        details
                            .Property(d => d.EntryCode)
                            .HasColumnName("ShipToEntryCode")
                            .HasMaxLength(DeliveryDetails.EntryCodeMaxLength);
                        details
                            .Property(d => d.CourierComment)
                            .HasColumnName("ShipToCourierComment")
                            .HasMaxLength(DeliveryDetails.CourierCommentMaxLength);

                        // A default, so a row the version before inserts during a rollout is not refused.
                        details
                            .Property(d => d.LeaveAtDoor)
                            .HasColumnName("ShipToLeaveAtDoor")
                            .HasDefaultValue(false);
                        details
                            .Property(d => d.Latitude)
                            .HasColumnName("ShipToLatitude")
                            .HasPrecision(DeliveryDetails.CoordinatePrecision, DeliveryDetails.CoordinateScale);
                        details
                            .Property(d => d.Longitude)
                            .HasColumnName("ShipToLongitude")
                            .HasPrecision(DeliveryDetails.CoordinatePrecision, DeliveryDetails.CoordinateScale);
                    });
            });

        // Optimistic concurrency — SQL Server maintains this automatically.
        builder.Property(o => o.Version).IsRowVersion();

        // The default is a row older than the column, or one the release beside this inserts: no line of it is taxed.
        builder.Property(o => o.PricesIncludeTax).HasDefaultValue(true);

        // Computed from the lines and the charges, not stored (ADR-337).
        builder.Ignore(o => o.Subtotal);
        builder.Ignore(o => o.DiscountTotal);
        builder.Ignore(o => o.ChargesTotal);
        builder.Ignore(o => o.TaxTotal);
        builder.Ignore(o => o.Total);

        // Stored, unlike the total, and nullable: a row older than them, or one the release beside this inserts,
        // reads as the total, which was then the amount to authorise (ADR-315).
        builder
            .Property<decimal?>("_authorisationAmount")
            .HasColumnName("AuthorisationAmount")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);
        builder
            .Property<decimal?>("_heldAmount")
            .HasColumnName("HeldAmount")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);

        // The default is a row older than the column, or one the release beside this inserts: no capture was heard of.
        builder.Property<bool>("_paymentCaptured").HasColumnName("PaymentCaptured").HasDefaultValue(false);

        // Null until that capture is heard of, as in a row older than the column (ADR-410).
        builder
            .Property<decimal?>("_paymentKept")
            .HasColumnName("PaymentKept")
            .HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);

        // Null on a row older than the columns, or one the release beside this inserts: held to no time. The window is
        // in ticks, since a time column stops short of a day and an operator may state more.
        builder.Property(o => o.PriceHeldUntil);
        builder.Property(o => o.PriceWindow).HasConversion<long?>();
        builder.Property(o => o.PriceLimit);
        builder.Property(o => o.PaymentAttempt).HasDefaultValue(1);

        // A packer's claim, in fields the aggregate alone reads as one; gone once the order is packed (ADR-330).
        builder
            .Property<PackerId?>("_packingClaimedBy")
            .HasColumnName("PackingClaimedBy")
            .HasConversion(id => id!.Value.Value, value => new PackerId(value));
        builder.Property<DateTimeOffset?>("_packingClaimedAt").HasColumnName("PackingClaimedAt");

        // The packing queue in its one order. Filtered, so an order pays for it only while it waits to be packed,
        // which with the packing step off is never.
        builder
            .HasIndex(o => new { o.PlacedAt, o.Id }, "IX_Orders_PackingQueue")
            .HasFilter("[Status] = N'Confirmed'");

        builder.Ignore(o => o.AuthorisationAmount);
        builder.Ignore(o => o.HeldAmount);
        builder.Ignore(o => o.DomainEvents);

        // A related entity, not an owned collection, so Money maps one way; the boundary is kept by reachability,
        // and IsRequired keeps the schema from admitting an orphan line (§7.2).
        builder
            .HasMany(o => o.Lines)
            .WithOne()
            .HasForeignKey("OrderId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(o => o.Lines)
            .HasField("_lines")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // On the lines' argument, and keyed under the order by its kind, which is one of a kind there (ADR-339).
        builder
            .HasMany(o => o.Charges)
            .WithOne()
            .HasForeignKey(OrderChargeConfiguration.OrderKey)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(o => o.Charges)
            .HasField("_charges")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // On the lines' argument, and keyed under the order, since a proposal's id is its sender's (ADR-335).
        builder
            .HasMany(o => o.Proposals)
            .WithOne()
            .HasForeignKey(AmendmentProposalConfiguration.OrderKey)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(o => o.Proposals)
            .HasField("_proposals")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(o => o.OpenProposal);
        builder.Ignore(o => o.PendingProposal);

        builder
            .HasMany(o => o.PriceProposals)
            .WithOne()
            .HasForeignKey(PriceProposalConfiguration.OrderKey)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(o => o.PriceProposals)
            .HasField("_priceProposals")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(o => o.OpenPriceProposal);
    }
}
