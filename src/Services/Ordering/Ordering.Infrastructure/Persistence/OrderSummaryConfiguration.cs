using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application;

namespace Ordering.Infrastructure.Persistence;

/// <summary>§6.6's order summary table, mapped here only so that <c>migrations add</c> emits it.</summary>
/// <remarks>Read and written by Dapper, never EF, so there is no <c>DbSet</c>; the columns are §6.6's DDL.</remarks>
internal sealed class OrderSummaryConfiguration : IEntityTypeConfiguration<OrderSummary>
{
    public void Configure(EntityTypeBuilder<OrderSummary> builder)
    {
        builder.ToTable("OrderSummaries", "ordering");
        builder.HasKey(s => s.OrderId);

        builder.Property(s => s.Status).HasMaxLength(32).IsUnicode(false);
        builder.Property(s => s.TotalAmount).HasPrecision(OrderAmounts.Precision, OrderAmounts.Scale);
        builder
            .Property(s => s.Currency)
            .HasMaxLength(3)
            .IsFixedLength()
            .IsUnicode(false);
        builder.Property(s => s.CancelReason).HasMaxLength(32).IsUnicode(false);

        // A JSON array of one id per line, so §7.2's 400 cap is no bound on it. The model's MaxLength is cleared
        // too, or the migration would carry the convention's 400 beside nvarchar(max).
        builder
            .Property(s => s.Products)
            .HasColumnType("nvarchar(max)")
            .Metadata
            .SetMaxLength(null);

        // §13.3's counted-once flags: a business counter is not idempotent, so its having fired is state.
        builder.Property(s => s.PlacedCounted).HasDefaultValue(false);
        builder.Property(s => s.CancelledCounted).HasDefaultValue(false);
        builder.Property(s => s.FulfilmentCounted).HasDefaultValue(false);

        // Keyed in the history page's whole order, the tiebreaker too: the clustered key the index would carry
        // otherwise is ascending, so a page ordered OrderId DESC would sort the customer's rows (§6.6).
        builder
            .HasIndex(s => new { s.CustomerId, s.PlacedAt, s.OrderId }, "IX_OrderSummaries_Customer_PlacedAt")
            .IsDescending(false, true, true)
            .IncludeProperties(s => new { s.Status, s.TotalAmount, s.Currency, s.LineCount });

        // Staff's list in its one order, whole and by status (ADR-274). No included columns, since a page's
        // lookups are bounded by its limit.
        builder
            .HasIndex(s => new { s.PlacedAt, s.OrderId }, "IX_OrderSummaries_PlacedAt")
            .IsDescending(true, true);
        builder
            .HasIndex(s => new { s.Status, s.PlacedAt, s.OrderId }, "IX_OrderSummaries_Status_PlacedAt")
            .IsDescending(false, true, true);
    }
}

/// <summary>A row of the table; CustomerId through PlacedAt stay null until the placement lands (§6.6).</summary>
internal sealed class OrderSummary
{
    public Guid OrderId { get; set; }
    public string Status { get; set; } = null!;
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? CustomerId { get; set; }
    public decimal? TotalAmount { get; set; }
    public string? Currency { get; set; }
    public int? LineCount { get; set; }
    public string? Products { get; set; }
    public DateTimeOffset? PlacedAt { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public string? CancelReason { get; set; }
    public int? Revision { get; set; }
    public int? PricedAttempt { get; set; }
    public bool PlacedCounted { get; set; }
    public bool CancelledCounted { get; set; }
    public bool FulfilmentCounted { get; set; }
}
