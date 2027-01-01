// Removed with: Ordering
using System.Data;
using Common.Application;

namespace Web.Bff.Privacy;

/// <summary>Whether an order's customer is erased, by <see cref="ErasureRequests"/>.</summary>
/// <remarks>On its own connection, after the projection's write has committed. A request the order itself names as one
/// it was placed after does not count (ADR-099).</remarks>
internal sealed class SqlErasedSubjects(IDbConnectionFactory connections) : IErasedSubjects
{
    public async Task<bool> IsErasedAsync(
        Guid subjectId,
        IReadOnlyCollection<Guid> placedAfter,
        DateTimeOffset sourcedAt,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        IReadOnlyList<Guid> naming = await ErasureRequests.RequestsNamingAsync(
            connection,
            transaction: null,
            subjectId,
            sourcedAt,
            ct);

        return naming.Any(r => !placedAfter.Contains(r));
    }
}
