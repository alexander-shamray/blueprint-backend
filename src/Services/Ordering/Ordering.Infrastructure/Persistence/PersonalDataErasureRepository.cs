using Common.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Ordering.Application.Privacy;

namespace Ordering.Infrastructure.Persistence;

internal sealed class PersonalDataErasureRepository(OrderingDbContext db) : IPersonalDataErasureRepository
{
    // A name, not a range on IX_Orders_CustomerId, whose locks depend on the plan each statement gets (ADR-137).
    // Owned by the transaction, so commit or rollback releases it; outside one it is refused and THROW stops the work.
    private const string LockSubjectSql =
        """
        DECLARE @taken int;
        EXEC @taken = sp_getapplock
            @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
        IF @taken < 0
        BEGIN
            DECLARE @refusal nvarchar(200) =
                FORMATMESSAGE('The customer''s erasure lock was not taken: sp_getapplock returned %d.', @taken);
            THROW 50001, @refusal, 1;
        END;
        """;

    // The number LockSubjectSql throws with, so a lock not taken is told from any other fault.
    internal const int LockNotTakenNumber = 50001;

    public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
        db.PersonalDataErasures.FirstOrDefaultAsync(e => e.Id == requestId, ct);

    public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) =>
        db.PersonalDataErasures.AnyAsync(e => e.Id == requestId && e.ClosedAt != null, ct);

    public async Task LockSubjectAsync(Guid subjectId, CancellationToken ct)
    {
        string resource = $"ordering.erasure.subject.{subjectId:N}";

        try
        {
            await db.Database.ExecuteSqlRawAsync(LockSubjectSql, [resource], ct);
        }
        catch (SqlException e) when (e.Number == LockNotTakenNumber)
        {
            throw new CustomerLockNotTakenException(resource, e);
        }
    }

    public async Task<IReadOnlyList<Guid>> RequestsErasingAsync(
        Guid subjectId,
        DateTimeOffset sourcedAt,
        CancellationToken ct)
    {
        DateTimeOffset since = PersonalDataErasure.AskedSince(sourcedAt);

        var rows = await db.PersonalDataErasures
            .AsNoTracking()
            .Where(e => e.ClosedAt == null || e.ClosedAt > since)
            .Select(e => new { RequestId = e.Id, e.SubjectHash })
            .ToListAsync(ct);

        return [.. rows.Where(r => PersonalDataErasure.HashSubject(r.RequestId, subjectId) == r.SubjectHash.Trim())
            .Select(r => r.RequestId)];
    }

    public void Add(PersonalDataErasure erasure) => db.Add(erasure);
}
