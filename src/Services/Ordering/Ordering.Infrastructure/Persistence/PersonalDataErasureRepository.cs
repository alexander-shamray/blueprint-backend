using System.Diagnostics;
using Common.Application;
using Common.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Ordering.Application.Privacy;

namespace Ordering.Infrastructure.Persistence;

internal sealed class PersonalDataErasureRepository(
    OrderingDbContext db,
    ICurrentUser currentUser,
    CustomerLockQueue queue)
    : IPersonalDataErasureRepository
{
    // A name, not a range on IX_Orders_CustomerId, whose locks depend on the plan each statement gets (ADR-137).
    // Owned by the transaction, so commit or rollback releases it; outside one it is refused and THROW stops the work.
    private const string LockSubjectSql =
        """
        DECLARE @taken int;
        EXEC @taken = sp_getapplock
            @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = {1};
        IF @taken < 0
        BEGIN
            DECLARE @refusal nvarchar(200) =
                FORMATMESSAGE('The customer''s erasure lock was not taken: sp_getapplock returned %d.', @taken);
            DECLARE @state tinyint = CASE @taken WHEN -1 THEN 1 ELSE 2 END;
            THROW 50001, @refusal, @state;
        END;
        """;

    // The number LockSubjectSql throws with, so a lock not taken is told from any other fault.
    internal const int LockNotTakenNumber = 50001;

    // The state it throws with where the engine says the wait ran out.
    private const byte TimedOutState = 1;

    internal static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);

    public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
        db.PersonalDataErasures.FirstOrDefaultAsync(e => e.Id == requestId, ct);

    public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) =>
        db.PersonalDataErasures.AnyAsync(e => e.Id == requestId && e.ClosedAt != null, ct);

    public async Task LockSubjectAsync(Guid subjectId, CancellationToken ct)
    {
        string resource = $"ordering.erasure.subject.{subjectId:N}";

        // A message or a worker's pass always waits: an erasure must not be refused because its subject is busy.
        if (!currentUser.IsAuthenticated)
        {
            await TakeLockAsync(resource, ct);
            return;
        }

        if (!queue.TryEnter(subjectId))
            throw CustomerLockNotTakenException.ForFullQueue(resource);

        try
        {
            await TakeLockAsync(resource, ct);
        }
        finally
        {
            queue.Leave(subjectId);
        }
    }

    private async Task TakeLockAsync(string resource, CancellationToken ct)
    {
        long asked = Stopwatch.GetTimestamp();
        TimeSpan left = LockWait;

        while (true)
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    LockSubjectSql,
                    [resource, (int)Math.Ceiling(left.TotalMilliseconds)],
                    ct);
                return;
            }
            catch (SqlException e) when (e.Number == LockNotTakenNumber)
            {
                left = LockWait - Stopwatch.GetElapsedTime(asked);

                // SQL Server can end a wait seconds early, so this clock says whether it ran out. The refusal leaves
                // the transaction open; a deadlock victim is not asked for again.
                if (e.State != TimedOutState || left <= TimeSpan.Zero)
                    throw new CustomerLockNotTakenException(resource, e);
            }
        }
    }

    public async Task<IReadOnlyList<Guid>> RequestsErasingAsync(
        Guid subjectId,
        DateTimeOffset sourcedAt,
        CancellationToken ct)
    {
        DateTimeOffset since = PersonalDataErasure.AskedSince(sourcedAt);
        IQueryable<PersonalDataErasure> asked = db.PersonalDataErasures
            .AsNoTracking()
            .Where(e => e.ClosedAt == null || e.ClosedAt > since);

        // No key, so no keyed row is this subject's. The caller's lock keeps an erasure of them from committing between
        // the two reads.
        if (!await IsKeyedAsync(ErasedSubjectKeyRow.KeyOf(subjectId), ct))
            asked = asked.Where(e => !EF.Property<bool>(e, SubjectKeyedConfiguration.SubjectKeyed));

        var rows = await asked
            .Select(e => new { RequestId = e.Id, e.SubjectHash })
            .ToListAsync(ct);

        return [.. rows.Where(r => PersonalDataErasure.HashSubject(r.RequestId, subjectId) == r.SubjectHash.Trim())
            .Select(r => r.RequestId)];
    }

    public void Add(PersonalDataErasure erasure) => db.Add(erasure);

    // Read and then added: the subject's lock keeps two requests for one subject from both finding it absent.
    public async Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct)
    {
        string key = ErasedSubjectKeyRow.KeyOf(subjectId);

        if (!await IsKeyedAsync(key, ct))
            db.Add(new ErasedSubjectKeyRow { SubjectKey = key });

        db.Entry(erasure).Property<bool>(SubjectKeyedConfiguration.SubjectKeyed).CurrentValue = true;
    }

    private Task<bool> IsKeyedAsync(string key, CancellationToken ct) =>
        db.Set<ErasedSubjectKeyRow>().AnyAsync(r => r.SubjectKey == key, ct);
}
