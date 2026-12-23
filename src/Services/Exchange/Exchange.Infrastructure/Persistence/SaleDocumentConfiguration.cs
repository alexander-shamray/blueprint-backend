using System.Text.Json;
using Exchange.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class SaleDocumentConfiguration : IEntityTypeConfiguration<SaleDocument>
{
    public void Configure(EntityTypeBuilder<SaleDocument> builder)
    {
        builder.ToTable("SaleDocuments", "exchange");
        builder.HasKey(d => d.Id);

        // The order's own key and no generated one: taken for generated, a document joining a known order is updated.
        builder
            .Property(d => d.Id)
            .HasColumnName("DocumentId")
            .HasConversion(id => id.Value, value => new DocumentId(value))
            .ValueGeneratedNever();
        builder
            .Property(d => d.Order)
            .HasColumnName("OrderId")
            .HasConversion(id => id.Value, value => new OrderId(value));
        builder
            .Property(d => d.ReplacedBy)
            .HasConversion(id => id!.Value.Value, value => new DocumentId(value));

        builder
            .Property(d => d.Content)
            .HasConversion(
                content => JsonSerializer.Serialize(content, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<DocumentContent>(json, (JsonSerializerOptions?)null)!)
            .HasColumnType("nvarchar(max)");

        // By name, never by number, or inserting a member reinterprets every row (§7.2).
        builder.Property(d => d.State).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.NextStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.RefusalReason).HasMaxLength(SaleRefusal.MaxReasonLength);
        builder.Property(d => d.RefusalMessage).HasMaxLength(SaleRefusal.MaxMessageLength);

        // A number names one document of its location, whatever the counter gave (ADR-367).
        builder.HasIndex(d => new { d.LocationId, d.Number }).IsUnique();

        // What a turn sends next, what a page of figures settles, and what a person reads: each over its own rows.
        builder
            .HasIndex(d => new { d.LocationId, d.Number }, "IX_SaleDocuments_Queued")
            .HasFilter($"[State] = N'{nameof(DocumentState.Queued)}'");
        builder
            .HasIndex(d => new { d.LocationId, d.NextStatusAt }, "IX_SaleDocuments_StatusOwed")
            .HasFilter("[NextStatus] IS NOT NULL");
        builder
            .HasIndex(d => new { d.LocationId, d.Number }, "IX_SaleDocuments_Unsettled")
            .IncludeProperties(d => new { d.State, d.ClosedAt, d.Order })
            .HasFilter("[SettledAt] IS NULL");
        builder
            .HasIndex(d => new { d.WrittenAt, d.Id }, "IX_SaleDocuments_Refusal")
            .HasFilter("[RefusalReason] IS NOT NULL");
    }
}
