using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>What an order's customer was asked and how it ended, reached only through <see cref="Order"/> (ADR-335).
/// </summary>
internal sealed class AmendmentProposalConfiguration : IEntityTypeConfiguration<AmendmentProposal>
{
    /// <summary>A shadow property, as the lines' key to their order is.</summary>
    public const string OrderKey = "OrderId";

    public void Configure(EntityTypeBuilder<AmendmentProposal> builder)
    {
        builder.ToTable("OrderAmendmentProposals", "ordering");

        builder.Property<OrderId>(OrderKey).HasConversion(id => id.Value, value => new OrderId(value));
        builder
            .Property(p => p.Id)
            .HasConversion(id => id.Value, value => new ProposalId(value))
            .ValueGeneratedNever();
        builder.HasKey(OrderKey, nameof(AmendmentProposal.Id));

        // By name (§7.2), and a concurrency token: closing one may change no column of the order, so the order's row
        // version cannot settle an answer against the timer.
        builder
            .Property(p => p.State)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsConcurrencyToken();

        // A JSON column, as the order's amendment ids are: the lines are applied and shown whole, never queried by.
        builder
            .Property(p => p.Lines)
            .HasConversion(
                lines => Write(lines),
                json => Read(json),
                new ValueComparer<IReadOnlyList<ProposedLine>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (h, line) => HashCode.Combine(h, line)),
                    v => v.ToList()))
            .HasColumnType("nvarchar(max)");
    }

    private static string Write(IReadOnlyList<ProposedLine> lines) =>
        JsonSerializer.Serialize(
            lines.Select(l => new StoredLine(
                l.LineId.Value,
                l.ProductId.Value,
                l.Unit,
                l.Quantity,
                l.UnitPrice,
                l.Replaces?.Value,
                l.ProductName,
                l.Tax?.Category,
                l.Tax?.Rate ?? 0m,
                l.Location?.Value,
                l.MovesTo?.Value)));

    private static IReadOnlyList<ProposedLine> Read(string json) =>
    [
        .. JsonSerializer.Deserialize<List<StoredLine>>(json)!.Select(l => new ProposedLine(
            new OrderLineId(l.LineId),
            new ProductId(l.ProductId),
            l.Unit,
            l.Quantity,
            l.UnitPrice,
            l.Replaces is { } replaced ? new OrderLineId(replaced) : null,
            l.ProductName,
            TaxRate.Of(l.TaxCategory, l.TaxRate),
            l.Location is { } location ? new LocationId(location) : null,
            l.MovesTo is { } to ? new LocationId(to) : null))
    ];

    /// <summary>The column's shape, which the packing read opens by these names.</summary>
    /// <remarks>The last five defaulted: a proposal older than them says none of it (ADR-337, ADR-358, ADR-381).
    /// </remarks>
    private sealed record StoredLine(
        Guid LineId,
        Guid ProductId,
        string Unit,
        decimal Quantity,
        decimal UnitPrice,
        Guid? Replaces,
        string? ProductName = null,
        string? TaxCategory = null,
        decimal TaxRate = 0m,
        Guid? Location = null,
        Guid? MovesTo = null);
}
