// Removed with: Privacy
using Web.Bff.Persistence;

namespace Web.Bff.Privacy;

/// <summary>What one more part of this host holds of a customer, erased in the request's own transaction.</summary>
public interface IErasureStep
{
    /// <summary>Deletes what the subject has here but what was made after the request, and counts it.</summary>
    /// <param name="db">The context whose open transaction the deletes join.</param>
    /// <param name="requestId">As the <c>ErasedUnder</c> columns' JSON spells it.</param>
    Task<int> EraseAsync(
        BffDbContext db,
        Guid subjectId,
        string requestId,
        DateTimeOffset erasedAt,
        CancellationToken ct);
}
