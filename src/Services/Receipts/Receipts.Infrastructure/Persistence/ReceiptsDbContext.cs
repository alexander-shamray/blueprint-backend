using Common.Domain;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Infrastructure.Persistence;

/// <summary>
/// Receipts's write-side context (§7.2), public because the architecture gates, not the access modifier,
/// keep it inside Infrastructure.
/// </summary>
public sealed class ReceiptsDbContext(DbContextOptions<ReceiptsDbContext> options) : DbContext(options)
{
    /// <summary>One row per order this service has heard of, in whichever event came first (ADR-354).</summary>
    public DbSet<OrderRecord> Orders => Set<OrderRecord>();

    /// <summary>The receipts due, each written with the event that made it so.</summary>
    public DbSet<Receipt> Receipts => Set<Receipt>();

    /// <summary>§9.4's outbox, on this context so a row enlists in the aggregate's transaction.</summary>
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    /// <summary>§9.5's inbox, declared so this context states its whole model.</summary>
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    /// <summary>§8.5's durable idempotency markers, declared on the same terms.</summary>
    public DbSet<IdempotencyMarker> IdempotencyMarkers => Set<IdempotencyMarker>();

    /// <summary>§11.7's audit rows, which hold a hash and no subject (ADR-092).</summary>
    public DbSet<PersonalDataErasure> PersonalDataErasures => Set<PersonalDataErasure>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        const string schema = "receipts";
        modelBuilder.HasDefaultSchema(schema);

        // §7.2 puts mapping in these classes, never in attributes on domain types.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ReceiptsDbContext).Assembly);

        // The scan reads this assembly alone, so the building block's tables are applied by name (ADR-264).
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration(schema));
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration(schema));
        modelBuilder.ApplyConfiguration(new IdempotencyMarkerConfiguration(schema));
        modelBuilder.ApplyConfiguration(new PersonalDataErasureConfiguration(schema));
    }

    /// <summary>§7.2's global conventions, which govern every row this context maps.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
        configurationBuilder.Properties<string>().HaveMaxLength(400);
        configurationBuilder.Properties<DateTimeOffset>().HaveColumnType("datetimeoffset(7)");
    }
}
