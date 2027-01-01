// Removed with: Ordering
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Web.Bff.Persistence.Configurations;

/// <summary>The <c>OrderProposals</c> table, configured in a class as §7.2 asks; found by the assembly scan.</summary>
internal sealed class OrderProposalRowConfiguration : IEntityTypeConfiguration<OrderProposalRow>
{
    public void Configure(EntityTypeBuilder<OrderProposalRow> builder)
    {
        builder.ToTable(
            "OrderProposals",
            BffSchema.Name,
            table => table.HasCheckConstraint(
                "CK_OrderProposals_Proposed",

                // One statement writes the five, so part of them is a defect to refuse.
                "([ProposedAt] IS NULL AND [ExpiresAt] IS NULL AND [Currency] IS NULL AND [TotalAmount] IS NULL " +
                "AND [Lines] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ExpiresAt] IS NOT NULL AND " +
                "[Currency] IS NOT NULL AND [TotalAmount] IS NOT NULL AND [Lines] IS NOT NULL)"));

        // Ordering's own key: a proposal's id is unique within its order (ADR-335).
        builder.HasKey(p => new { p.OrderId, p.ProposalId });
        builder.Property(p => p.ProposalId).ValueGeneratedNever();
        builder.Property(p => p.Currency).HasMaxLength(ProjectionLimits.CurrencyLength);
        builder.Property(p => p.Lines).HasColumnType("nvarchar(max)");

        // Cascade, so erasing a buyer's orders takes their proposals in the same statement.
        builder
            .HasOne<OrderRow>()
            .WithMany()
            .HasForeignKey(p => p.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
