using Exchange.Domain.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Exchange.Infrastructure.Persistence;

internal sealed class ImportFlowConfiguration : IEntityTypeConfiguration<ImportFlow>
{
    public void Configure(EntityTypeBuilder<ImportFlow> builder)
    {
        builder.ToTable("ImportFlows", "exchange");
        builder.HasKey(f => f.Id);
        builder
            .Property(f => f.Id)
            .HasConversion(id => id.Value, value => new FlowKey(value))
            .HasMaxLength(FlowKey.MaxLength)
            .IsUnicode(false)
            .ValueGeneratedNever();

        // By name, never by number, or inserting a member reinterprets every row (§7.2).
        builder.Property(f => f.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(f => f.Cursor).HasMaxLength(ImportFlow.MaxCursorLength);

        builder.Property(f => f.Version).HasColumnName("RowVersion").IsRowVersion();
        builder.Ignore(f => f.DomainEvents);
    }
}
