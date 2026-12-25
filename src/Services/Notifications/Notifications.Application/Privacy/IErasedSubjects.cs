namespace Notifications.Application.Privacy;

/// <summary>Whether Notifications has erased a subject, read from its audit rows and its key, which hold only
/// hashes (ADR-092, ADR-390).</summary>
public interface IErasedSubjects
{
    /// <summary>True when a request that counts erased the subject.</summary>
    /// <param name="placedAfter">The requests the order was placed under, whose rows do not count (ADR-099).</param>
    /// <param name="sourcedAt">No later than the data was taken from its owner; a request that closed well before
    /// it does not count (ADR-139).</param>
    Task<bool> IsErasedAsync(
        Guid subjectId,
        IReadOnlyCollection<Guid> placedAfter,
        DateTimeOffset sourcedAt,
        CancellationToken ct);
}
