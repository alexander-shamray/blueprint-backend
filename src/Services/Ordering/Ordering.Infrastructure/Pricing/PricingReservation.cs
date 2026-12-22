using Common.Infrastructure.Tracing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Pricing;

/// <summary>One reservation the pricing service was asked for, until it is released or its order ships (ADR-352).
/// </summary>
/// <remarks>A technical row and no domain type: the order's own status says which call is owed, so no handler that
/// confirms or cancels an order writes here (ADR-352).</remarks>
internal sealed class PricingReservation
{
    public Guid OrderId { get; set; }

    public PricingReservationState State { get; set; }

    /// <summary>The call last found owed, whose age <see cref="OwedSince"/> counts.</summary>
    public ReservationCall? Owed { get; set; }

    public DateTimeOffset? OwedSince { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }
}

internal enum PricingReservationState
{
    /// <summary>Written before the service is asked, so a reservation whose answer was lost is known.</summary>
    Asked,

    /// <summary>An order was placed on it, in the same transaction.</summary>
    Kept,

    /// <summary>Owed a release whatever its order became: none was placed on it, or a person sent a release again.
    /// </summary>
    GivenBack,

    Committed,

    /// <summary>For a person: the order is confirmed, and the service never took the commit.</summary>
    CommitGivenUp,

    /// <summary>For a person: the service may still hold what nobody bought.</summary>
    ReleaseGivenUp
}

/// <summary>What ends a reservation.</summary>
internal enum ReservationCall
{
    Commit,
    Release
}

internal sealed class PricingReservationConfiguration : IEntityTypeConfiguration<PricingReservation>
{
    public void Configure(EntityTypeBuilder<PricingReservation> builder)
    {
        builder.ToTable("PricingReservations", "ordering");

        builder.HasKey(r => r.OrderId);
        builder.Property(r => r.OrderId).ValueGeneratedNever();

        builder
            .Property(r => r.State)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsUnicode(false);

        builder
            .Property(r => r.Owed)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsUnicode(false);

        StagedTraceColumns.Map(builder);
    }
}
