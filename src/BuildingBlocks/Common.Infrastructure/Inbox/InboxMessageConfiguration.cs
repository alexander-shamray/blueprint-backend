using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Common.Infrastructure.Inbox;

/// <summary>§9.5's table, mapped once for every consuming host; only the schema is its own (ADR-264).</summary>
public sealed class InboxMessageConfiguration(string schema) : IEntityTypeConfiguration<InboxMessage>
{
    public void Configure(EntityTypeBuilder<InboxMessage> builder)
    {
        builder.ToTable("InboxMessages", schema);

        // §9.5's composite key: one host may bind a type on two endpoints, and each must process it.
        builder.HasKey(m => new { m.MessageId, m.Endpoint });

        // nvarchar, because narrowing half a key lets an encoding decide whether a message is delivered.
        builder
            .Property(m => m.Endpoint)
            .HasMaxLength(InboxMessage.EndpointMaxLength)

            // BIN2, because queue names are case-sensitive and matched exactly, and this column is half a key.
            .UseCollation("Latin1_General_BIN2");

        // No index on HandledAt: one keyed on it put every insert on its last page, and would copy the whole
        // clustered key besides, so the purge scans the clustered index for the column instead (ADR-186).
    }
}
