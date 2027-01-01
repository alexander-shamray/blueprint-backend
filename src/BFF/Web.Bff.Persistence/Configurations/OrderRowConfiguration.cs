// Removed with: Ordering
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Web.Bff.Persistence.Configurations;

/// <summary>The <c>Orders</c> table, configured in a class as §7.2 asks; found by the assembly scan.</summary>
internal sealed class OrderRowConfiguration : IEntityTypeConfiguration<OrderRow>
{
    public void Configure(EntityTypeBuilder<OrderRow> builder)
    {
        builder.ToTable(
            "Orders",
            BffSchema.Name,
            table =>
            {
                // Each pair is written by one handler in one statement, so half of one is a defect to refuse.
                table.HasCheckConstraint("CK_Orders_Total", Together("Currency", "TotalAmount"));

                // Only a placement carries it, and an amendment may have written the currency and the total alone.
                table.HasCheckConstraint(
                    "CK_Orders_AuthorisationAmount",
                    "[AuthorisationAmount] IS NULL OR [Currency] IS NOT NULL");
                table.HasCheckConstraint("CK_Orders_Breakdown", "[Breakdown] IS NULL OR [Currency] IS NOT NULL");
                table.HasCheckConstraint("CK_Orders_Cancellation", Together("CancelledAt", "CancelOutcome"));
                table.HasCheckConstraint("CK_Orders_Authorisation", Together("AuthorisedAt", "AuthorisedAmount"));
                table.HasCheckConstraint("CK_Orders_Capture", Together("CapturedAt", "CapturedAmount"));
                table.HasCheckConstraint("CK_Orders_Refund", Together("RefundedAt", "RefundedAmount"));
                table.HasCheckConstraint(
                    "CK_Orders_PaymentAction",
                    Together("PaymentActionKind", "PaymentActionExpiresAt"));

                // An amount is a number the client cannot render without its currency, and the currency is written by
                // the same statement as the first amount, so it is present exactly when any amount is (§10.7).
                table.HasCheckConstraint(
                    "CK_Orders_PaymentCurrency",
                    "([PaymentCurrency] IS NULL AND [AuthorisedAmount] IS NULL AND [CapturedAmount] IS NULL AND " +
                    "[RefundedAmount] IS NULL) OR ([PaymentCurrency] IS NOT NULL AND " +
                    "([AuthorisedAmount] IS NOT NULL OR [CapturedAmount] IS NOT NULL OR " +
                    "[RefundedAmount] IS NOT NULL))");

                // E.6.10's closed vocabulary; a NULL passes, as a CHECK on an unknown does.
                table.HasCheckConstraint(
                    "CK_Orders_CancelOutcome",
                    $"[CancelOutcome] IN (N'{CancelOutcomes.Cancelled}', N'{CancelOutcomes.OutOfStock}', " +
                    $"N'{CancelOutcomes.Declined}')");

                // ADR-248's two kinds, which the handler keeps to before it writes.
                table.HasCheckConstraint(
                    "CK_Orders_PaymentActionKind",
                    $"[PaymentActionKind] IN (N'{PaymentActionKinds.Redirect}', N'{PaymentActionKinds.Display}')");
            });

        // The order's own id, where every handler's MERGE meets: two first arrivals cannot both insert.
        builder.HasKey(o => o.OrderId);
        builder.Property(o => o.OrderId).ValueGeneratedNever();

        builder.Property(o => o.Currency).HasMaxLength(ProjectionLimits.CurrencyLength);
        builder.Property(o => o.Breakdown).HasColumnType("nvarchar(max)");
        builder.Property(o => o.Repricing).HasColumnType("nvarchar(max)");

        // The placement's own, so a row that any event creates is one whose prices nothing has moved (ADR-416).
        builder.Property(o => o.PricedAttempt).HasDefaultValue(1);
        builder.Property(o => o.PaymentCurrency).HasMaxLength(ProjectionLimits.CurrencyLength);
        builder.Property(o => o.CancelOutcome).HasMaxLength(ProjectionLimits.CancelOutcomeMaxLength);
        builder.Property(o => o.TrackingNumber).HasMaxLength(ProjectionLimits.TrackingNumberMaxLength);
        builder.Property(o => o.PaymentActionKind).HasMaxLength(ProjectionLimits.PaymentActionKindMaxLength);

        // Written by the Ordering events' MERGEs, so a row an earlier event made carries the empty list (ADR-099).
        builder.Property(o => o.ErasedUnder).HasColumnType("nvarchar(max)").HasDefaultValueSql("N'[]'");

        // The list's keyset seek (§10.7), filtered so it never reads a row with no owner. It includes every column the
        // page reads, so the walk pays no lookup a row and the planner never prices a scan and a sort below it, as
        // ADR-179 argues for Catalog's; every handler's MERGE updates it as well as the row.
        builder
            .HasIndex(o => new { o.CustomerId, o.FirstSeenAt, o.OrderId })
            .HasDatabaseName("IX_Orders_Owned")
            .IsDescending(false, true, true)
            .HasFilter("[CustomerId] IS NOT NULL")
            .IncludeProperties(o => new
            {
                o.Currency,
                o.TotalAmount,
                o.PlacedAt,
                o.ConfirmedAt,
                o.DispatchedAt,
                o.DeliveredAt,
                o.CancelledAt,
                o.CancelOutcome,
                o.AuthorisedAt,
                o.AuthorisedAmount,
                o.RefundedAt,
                o.RefundedAmount,
                o.PaymentCurrency,
                o.TrackingNumber,
                o.AsOf
            });

        // The unattributed gauge's seek: unowned rows alone, oldest first.
        builder
            .HasIndex(o => o.FirstSeenAt)
            .HasDatabaseName("IX_Orders_Unattributed")
            .HasFilter("[CustomerId] IS NULL");
    }

    private static string Together(string first, string second) =>
        $"([{first}] IS NULL AND [{second}] IS NULL) OR ([{first}] IS NOT NULL AND [{second}] IS NOT NULL)";
}
