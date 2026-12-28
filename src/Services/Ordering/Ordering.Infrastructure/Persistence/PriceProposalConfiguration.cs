using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>The new prices an unpaid order's customer was shown and what they answered, reached only through
/// <see cref="Order"/>.</summary>
/// <remarks>Keyed and written as <see cref="AmendmentProposalConfiguration"/>'s rows are, on its reasons. It names
/// nobody, so an erasure leaves it (§11.7).</remarks>
internal sealed class PriceProposalConfiguration : IEntityTypeConfiguration<PriceProposal>
{
    /// <summary>A shadow property, as the lines' key to their order is.</summary>
    public const string OrderKey = "OrderId";

    public void Configure(EntityTypeBuilder<PriceProposal> builder)
    {
        builder.ToTable("OrderPriceProposals", "ordering");

        builder.Property<OrderId>(OrderKey).HasConversion(id => id.Value, value => new OrderId(value));
        builder
            .Property(p => p.Id)
            .HasConversion(id => id.Value, value => new ProposalId(value))
            .ValueGeneratedNever();
        builder.HasKey(OrderKey, nameof(PriceProposal.Id));

        builder
            .Property(p => p.State)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsConcurrencyToken();

        builder
            .Property(p => p.Lines)
            .HasConversion(
                lines => Write(lines),
                json => Read(json),
                new ValueComparer<IReadOnlyList<ProposedLinePrice>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, line) => HashCode.Combine(h, line)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)");
    }

    private static string Write(IReadOnlyList<ProposedLinePrice> lines) =>
        JsonSerializer.Serialize(lines.Select(l => new StoredLine(l.LineId.Value, l.HeldUnitPrice, l.UnitPrice)));

    private static IReadOnlyList<ProposedLinePrice> Read(string json) =>
    [
        .. JsonSerializer.Deserialize<List<StoredLine>>(json)!.Select(l => new ProposedLinePrice(
            new OrderLineId(l.LineId),
            l.HeldUnitPrice,
            l.UnitPrice))
    ];

    private sealed record StoredLine(Guid LineId, decimal HeldUnitPrice, decimal UnitPrice);
}
