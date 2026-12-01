using Microsoft.EntityFrameworkCore;

namespace Common.Infrastructure.Migration;

/// <summary>What one migrator tells the shared runner: the schema its log names, and whether §14.3 seeds it.</summary>
/// <remarks>A migrator with no seeder says nothing of seeding, where one with a closed gate says so (§14.3).</remarks>
public sealed record MigrationSubject<TContext>(string Schema, bool Seeds)
    where TContext : DbContext;
