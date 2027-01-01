// Removed with: Ordering
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Web.Bff.Persistence.Configurations;

/// <summary>The <c>OrderPriceProposals</c> table, configured in a class as §7.2 asks; found by the assembly scan.
/// </summary>
internal sealed class OrderPriceProposalRowConfiguration : IEntityTypeConfiguration<OrderPriceProposalRow>
{
    // One statement writes them all, so part of them is a defect to refuse.
    private static readonly string[] Proposed =
    [
        "ProposedAt",
        "ExpiresAt",
        "Attempt",
        "Currency",
        "HeldTotalAmount",
        "TotalAmount",
        "HeldAuthorisationAmount",
        "AuthorisationAmount",
        "Lines"
    ];

    public void Configure(EntityTypeBuilder<OrderPriceProposalRow> builder)
    {
        builder.ToTable(
            "OrderPriceProposals",
            BffSchema.Name,
            table => table.HasCheckConstraint(
                "CK_OrderPriceProposals_Proposed",
                $"({All("IS NULL")}) OR ({All("IS NOT NULL")})"));

        // Ordering's own key: a proposal's id is unique within its order.
        builder.HasKey(p => new { p.OrderId, p.ProposalId });
        builder.Property(p => p.ProposalId).ValueGeneratedNever();
        builder.Property(p => p.Currency).HasMaxLength(ProjectionLimits.CurrencyLength);
        builder.Property(p => p.Lines).HasColumnType("nvarchar(max)");
        builder.Property(p => p.Outcome).HasMaxLength(ProjectionLimits.PriceOutcomeMaxLength);

        // Cascade, so erasing a buyer's orders takes their proposals in the same statement.
        builder
            .HasOne<OrderRow>()
            .WithMany()
            .HasForeignKey(p => p.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static string All(string state) =>
        string.Join(" AND ", Proposed.Select(column => $"[{column}] {state}"));
}
