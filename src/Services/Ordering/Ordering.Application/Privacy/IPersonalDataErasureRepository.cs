using Common.Domain;

namespace Ordering.Application.Privacy;

/// <summary>The audit rows of §11.7's erasure, looked up by the request so a reissue finds its own (ADR-092).</summary>
public interface IPersonalDataErasureRepository
{
    Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct);

    /// <summary>True once Privacy's close of the request has reached its row here (ADR-139).</summary>
    Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct);

    /// <summary>Holds the subject until the unit commits, so a placement, a customer's own change of their cart, a
    /// derivation of their regular purchases, their switch for it and an erasure run one after another (ADR-137,
    /// ADR-353).</summary>
    /// <exception cref="CustomerLockNotTakenException">The lock stayed held past the wait, or too many of the caller's
    /// requests waited for it already (ADR-430).</exception>
    Task LockSubjectAsync(Guid subjectId, CancellationToken ct);

    /// <summary>The requests this holder has already erased the subject under, for an order to carry
    /// (ADR-099).</summary>
    /// <param name="sourcedAt">No later than the order took the data from its owner; a request that closed well
    /// before it is not listed (ADR-139).</param>
    /// <remarks>Asked under the subject's lock. Tries each row a key does not rule out (ADR-092, ADR-390).</remarks>
    Task<IReadOnlyList<Guid>> RequestsErasingAsync(Guid subjectId, DateTimeOffset sourcedAt, CancellationToken ct);

    void Add(PersonalDataErasure erasure);

    /// <summary>Keeps that the subject was erased, so a check about anybody else need not try this row's hash
    /// (ADR-390).</summary>
    /// <param name="erasure">A row this unit added or read, under <see cref="LockSubjectAsync"/>.</param>
    Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct);
}
