using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Common.Infrastructure.Migration;

/// <summary>§7.1's isolation read, <c>Database.Migrate()</c> (§7.4), §14.3's gated seed, and the exit code.</summary>
/// <remarks>
/// Every migrator runs it through its Infrastructure's <c>MigratorCommand</c>, since §4.2 keeps the migrator from
/// naming a Common.* type. A type, since the exit code is the whole contract with §7.4's <c>backoffLimit</c>.
/// </remarks>
public sealed class MigrationRunner<TContext>(
    TContext db,
    ILogger<MigrationRunner<TContext>> logger,
    MigrationSubject<TContext> subject,
    // The default, not the annotation, is what lets the container build this with no seed registered (§14.3).
    MigrationSeed<TContext>? seed = null)
    where TContext : DbContext
{
    private static readonly Action<ILogger, int, string, Exception?> Applying =
        LoggerMessage.Define<int, string>(
            LogLevel.Information,
            new EventId(1, nameof(Applying)),
            "Applying {Count} pending migration(s): {Migrations}");

    private static readonly Action<ILogger, string, Exception?> AlreadyCurrent =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(2, nameof(AlreadyCurrent)),
            "{Schema} schema is already current; nothing to apply.");

    private static readonly Action<ILogger, string, Exception?> Applied =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(3, nameof(Applied)),
            "{Schema} schema migrated.");

    private static readonly Action<ILogger, string, Exception?> Failed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(4, nameof(Failed)),
            // Not "unchanged": a later migration can fail after an earlier one has committed.
            "{Schema} migration failed; the schema may be partially applied. The job exits non-zero.");

    private static readonly Action<ILogger, Exception?> NotSeeding =
        LoggerMessage.Define(
            LogLevel.Information,
            new EventId(5, nameof(NotSeeding)),
            "Not seeding: Seed:Enabled is not true, or the environment is not Development.");

    private static readonly Action<ILogger, string, Exception?> SeedFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(6, nameof(SeedFailed)),
            "{Schema} schema migrated, but the seed failed. The job exits non-zero.");

    /// <returns>0 once every pending migration has applied and any seed has run; 1 if either threw.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        try
        {
            // §7.1's isolation, read before any DDL so a refused database is left as it was (ADR-185).
            if (await IsolationRefusalAsync(db, ct) is { } refusal)
                throw new InvalidOperationException(refusal);

            // Read before applying, so the log says what this run did.
            string[] pending = [.. await db.Database.GetPendingMigrationsAsync(ct)];

            if (pending.Length == 0)
                AlreadyCurrent(logger, subject.Schema, null);
            else
                Applying(logger, pending.Length, string.Join(", ", pending), null);

            // Applying nothing is a success: the pre-upgrade hook reruns on every deploy (§7.4).
            await db.Database.MigrateAsync(ct);

            Applied(logger, subject.Schema, null);
        }
        catch (Exception ex)
        {
            // Broad on purpose: every failure here means the deploy must not proceed, and an escaped exception
            // would exit without the sentence an operator needs.
            Failed(logger, subject.Schema, ex);
            return 1;
        }

        if (!subject.Seeds)
            return 0;

        // Said either way, since a gate closed in silence reads exactly like a seeder that is broken (§14.3).
        if (seed is null)
        {
            NotSeeding(logger, null);
            return 0;
        }

        try
        {
            await seed.RunAsync(ct);
            return 0;
        }
        catch (Exception ex)
        {
            // Not Failed: the schema is whole by now, and that sentence would send the operator to it.
            SeedFailed(logger, subject.Schema, ex);
            return 1;
        }
    }

    /// <returns>Null for a database not yet made: the provider's CREATE DATABASE then sets it (ADR-185).</returns>
    /// <remarks>Exists, not CanConnect, which reads any failure as absent and would skip §7.4's read.</remarks>
    private static async Task<string?> IsolationRefusalAsync(DbContext db, CancellationToken ct) =>
        await db.Database.GetService<IRelationalDatabaseCreator>().ExistsAsync(ct)
            ? await ReadCommittedSnapshot.RefusalAsync(db.Database.GetDbConnection(), ct)
            : null;
}
