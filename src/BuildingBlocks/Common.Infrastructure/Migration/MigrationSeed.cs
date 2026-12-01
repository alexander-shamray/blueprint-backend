using Microsoft.EntityFrameworkCore;

namespace Common.Infrastructure.Migration;

/// <summary>§14.3's seed step, registered only when its gate is open, so a closed gate has none.</summary>
/// <remarks>
/// A delegate over the seeder rather than an interface it implements: the seeders live in the migrator, which §4.2
/// keeps from naming a Common.* type.
/// </remarks>
public sealed class MigrationSeed<TContext>(Func<CancellationToken, Task> seed)
    where TContext : DbContext
{
    public Task RunAsync(CancellationToken ct) => seed(ct);
}
