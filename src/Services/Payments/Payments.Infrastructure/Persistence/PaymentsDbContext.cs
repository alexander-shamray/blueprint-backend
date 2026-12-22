using Common.Domain;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.Infrastructure.Tracing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Refunds;

namespace Payments.Infrastructure.Persistence;

/// <summary>The write-side context (§7.2); the architecture gates, not the modifier, confine it.</summary>
public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options)
{
    /// <summary>§9.4's outbox, on this context so the row enlists in the aggregate's transaction.</summary>
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    /// <summary>§9.5's inbox; common code reaches it through <c>Set</c>, so the property states the model.</summary>
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    /// <summary>§8.5's markers; common code reaches them through <c>Set</c>, so this states the model.</summary>
    public DbSet<IdempotencyMarker> IdempotencyMarkers => Set<IdempotencyMarker>();

    /// <summary>§3.2's aggregate.</summary>
    public DbSet<PaymentIntent> PaymentIntents => Set<PaymentIntent>();

    /// <summary>§3.2's second aggregate: the money a cancellation voided back.</summary>
    public DbSet<Refund> Refunds => Set<Refund>();

    /// <summary>ADR-241's log of what each channel reported; rows, not an aggregate.</summary>
    public DbSet<PaymentNotification> PaymentNotifications => Set<PaymentNotification>();

    /// <summary>§11.7's audit rows: a hash, a count and two times per request, holding no personal data.</summary>
    public DbSet<PersonalDataErasure> PersonalDataErasures => Set<PersonalDataErasure>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        const string schema = "payments";
        modelBuilder.HasDefaultSchema(schema);

        // §7.2 maps in configuration classes, never attributes, which would put EF Core in Payments.Domain.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaymentsDbContext).Assembly);

        // The scan reads this assembly alone, so the building block's tables are applied by name (ADR-264).
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration(schema));
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration(schema));
        modelBuilder.ApplyConfiguration(new IdempotencyMarkerConfiguration(schema));
        modelBuilder.ApplyConfiguration(new PersonalDataErasureConfiguration(schema));
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampOwedChecks();

        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    // cancellationToken, not ct: CA1725 keeps the base's name, an error under ADR-019.
    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        StampOwedChecks();

        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>§7.2's global conventions, for every row this context maps.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
        configurationBuilder.Properties<string>().HaveMaxLength(400);
        configurationBuilder.Properties<DateTimeOffset>().HaveColumnType("datetimeoffset(7)");
    }

    // Every write that makes a check owed, so the reconciliation pass links to the trace that asked for it (§9.4).
    // Here and not in a handler, because several set NextCheckAt and none knows of a trace.
    private void StampOwedChecks()
    {
        foreach (EntityEntry<PaymentIntent> entry in ChangeTracker.Entries<PaymentIntent>())
        {
            if (entry.Entity.NextCheckAt is not null &&
                (entry.State == EntityState.Added ||
                    (entry.State == EntityState.Modified && entry.Property(i => i.NextCheckAt).IsModified)))
            {
                StagedTraceColumns.Stamp(entry);
            }
        }
    }
}
