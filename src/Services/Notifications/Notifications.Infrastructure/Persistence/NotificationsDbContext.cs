using Common.Domain;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Notifications.Application.Records;

namespace Notifications.Infrastructure.Persistence;

/// <summary>
/// Notifications's write-side context (§7.2), public because the architecture gates, not the access modifier,
/// keep it inside Infrastructure.
/// </summary>
public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    /// <summary>§3.2's record of every notice owed.</summary>
    public DbSet<Notification> NotificationLog => Set<Notification>();

    /// <summary>The push design's one row per push notice and installation, each sent and ended alone.</summary>
    public DbSet<PushDelivery> PushDeliveries => Set<PushDelivery>();

    /// <summary>ADR-017's local projection of Ordering's events, which other notices wait on for a customer.</summary>
    public DbSet<OrderRecord> OrderRecords => Set<OrderRecord>();

    /// <summary>§9.5's inbox.</summary>
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    /// <summary>§8.5's durable idempotency markers.</summary>
    public DbSet<IdempotencyMarker> IdempotencyMarkers => Set<IdempotencyMarker>();

    /// <summary>§11.7's audit rows: a hash, a count and two times per request, holding no personal data.</summary>
    public DbSet<PersonalDataErasure> PersonalDataErasures => Set<PersonalDataErasure>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        const string schema = "notifications";
        modelBuilder.HasDefaultSchema(schema);

        // §7.2 puts mapping in these classes, never in attributes on domain types.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NotificationsDbContext).Assembly);

        // The scan reads this assembly alone, so the building block's tables are applied by name (ADR-264).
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
