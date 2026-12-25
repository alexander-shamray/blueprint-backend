using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests;

/// <summary>§5.6's repository for <see cref="ErasureRequest"/>.</summary>
public interface IErasureRequestRepository
{
    /// <summary>
    /// The request of this kind still carrying this subject's id, which is the one that has not closed: a closed one
    /// has handed the id over to the hash its holders' rows carry (ADR-092, ADR-276). Runs inside the unit of work,
    /// since it takes the subject's lock for the transaction (§6.3).
    /// </summary>
    Task<ErasureRequest?> GetUnclosedForSubjectAsync(Guid subjectId, SubjectKind kind, CancellationToken ct);

    /// <summary>The newest request of this kind about this subject that closed after <paramref name="since"/>, or
    /// null; only its hash names the subject by then (ADR-092).</summary>
    Task<Guid?> GetIdClosedSinceAsync(Guid subjectId, SubjectKind kind, DateTimeOffset since, CancellationToken ct);

    /// <summary>
    /// One request by id, tracked, with its holders' answers. Runs inside the unit of work, since it takes the
    /// request's lock for the transaction: six holders answering at once are taken in turn, not retried (§6.3).
    /// </summary>
    Task<ErasureRequest?> GetLockedAsync(Guid requestId, CancellationToken ct);

    void Add(ErasureRequest request);
}
