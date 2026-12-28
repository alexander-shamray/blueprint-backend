using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application;
using Ordering.Infrastructure.Messaging;

namespace Ordering.Infrastructure.Persistence;

/// <summary>§9.6's saga table, on this context so the instance lives in the service's own database.</summary>
/// <remarks>No <c>RowVersion</c>: the repository's pessimistic mode takes row locks instead (§9.6).</remarks>
internal sealed class OrderFulfilmentStateConfiguration : IEntityTypeConfiguration<OrderFulfilmentState>
{
    public const string StateAgeIndex = "IX_OrderFulfilmentStates_CurrentState_StateEnteredAt";

    public void Configure(EntityTypeBuilder<OrderFulfilmentState> builder)
    {
        builder.ToTable("OrderFulfilmentStates", "ordering");

        builder.HasKey(s => s.CorrelationId);

        // The types §9.6's DDL prints, column for column; varchar, since every value is ASCII.
        builder
            .Property(s => s.CurrentState)
            .HasMaxLength(64)
            .IsUnicode(false)
            .IsRequired();

        builder
            .Property(s => s.Currency)
            .HasMaxLength(3)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired();

        builder.Property(s => s.Total).HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);

        // Nullable, as StateEnteredAt is: the release beside this one starts instances that do not write it.
        builder.Property(s => s.AuthorisationAmount).HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);

        // A shadow property the machine cannot read, kept only for §7.4's expand/contract (ADR-028): §15.5's
        // canary runs a build that still writes it, and the empty-GUID default names nobody (§9.6).
        builder
            .Property<Guid>("CustomerId")
            .HasDefaultValue(Guid.Empty);

        // No default and nullable: the release beside this one does not write it, and a stamp SQL Server invented
        // for its rows would be a time the order never entered anything (§9.6).
        builder.Property(s => s.StateEnteredAt);

        // Defaulted, since the release beside this one starts instances that write neither (§9.6).
        builder.Property(s => s.PaymentAttempt).HasDefaultValue(1);
        builder.Property(s => s.PriceCheckPending).HasDefaultValue(false);

        // Nullable here and not on the instance: a saga that never compensates stores NULL.
        builder
            .Property(s => s.CancelReason)
            .HasMaxLength(32)
            .IsUnicode(false)
            .IsRequired(false);

        // Backs the stuck-process gauge (§13.6), which asks each state for its oldest entry on every collection.
        builder
            .HasIndex(s => new { s.CurrentState, s.StateEnteredAt })
            .IncludeProperties(s => s.StartedAt)
            .HasDatabaseName(StateAgeIndex);
    }
}
