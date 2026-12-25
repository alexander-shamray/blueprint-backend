using System.Diagnostics;
using Common.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Privacy.Application.ErasureRequests;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Infrastructure.Persistence;

internal sealed class ErasureRequestRepository(PrivacyDbContext db) : IErasureRequestRepository
{
    // Owned by the transaction, so it is released at commit or rollback and a crash strands nothing (§6.3).
    // A negative return is a lock not taken, which must stop the work rather than let it race.
    private const string TakeLockSql =
        """
        DECLARE @taken int;
        EXEC @taken = sp_getapplock
            @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = {1};
        IF @taken < 0
        BEGIN
            DECLARE @refusal nvarchar(200) =
                FORMATMESSAGE('The erasure lock was not taken: sp_getapplock returned %d.', @taken);
            DECLARE @state tinyint = CASE @taken WHEN -1 THEN 1 ELSE 2 END;
            THROW 50001, @refusal, @state;
        END;
        """;

    // The number TakeLockSql throws with, so a lock not taken is told from any other fault.
    internal const int LockNotTakenNumber = 50001;

    // The state it throws with where the engine says the wait ran out.
    private const byte TimedOutState = 1;

    internal static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Serialised per subject, whichever the kind: a second raise waits for the first to commit and then finds its
    /// request, instead of losing on the unique index with a fault (TakeLockSql).
    /// </summary>
    public async Task<ErasureRequest?> GetUnclosedForSubjectAsync(
        Guid subjectId,
        SubjectKind kind,
        CancellationToken ct)
    {
        await TakeLockAsync($"privacy.erasure.subject.{subjectId:N}", ct);

        return await db.ErasureRequests.FirstOrDefaultAsync(
            r => r.SubjectId == subjectId && r.SubjectKind == kind,
            ct);
    }

    /// <remarks>The hash is salted by its request (ADR-095), so each row the window holds is tried in turn.</remarks>
    public async Task<Guid?> GetIdClosedSinceAsync(
        Guid subjectId,
        SubjectKind kind,
        DateTimeOffset since,
        CancellationToken ct)
    {
        var closed = await db.ErasureRequests
            .Where(r => r.ClosedAt > since && r.SubjectKind == kind)
            .OrderByDescending(r => r.ClosedAt)
            .Select(r => new { r.Id, r.SubjectHash })
            .ToListAsync(ct);

        return closed.Find(r => r.SubjectHash == PersonalDataErasure.HashSubject(r.Id, subjectId))?.Id;
    }

    /// <summary>
    /// Serialised per request: the holders' answers arrive together, and each is taken in turn against the row the
    /// last one left, so none is lost to a concurrency fault and none needs a retry (TakeLockSql).
    /// </summary>
    public async Task<ErasureRequest?> GetLockedAsync(Guid requestId, CancellationToken ct)
    {
        await TakeLockAsync($"privacy.erasure.request.{requestId:N}", ct);

        return await db.ErasureRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
    }

    public void Add(ErasureRequest request) => db.ErasureRequests.Add(request);

    private async Task TakeLockAsync(string resource, CancellationToken ct)
    {
        long asked = Stopwatch.GetTimestamp();
        TimeSpan left = LockWait;

        while (true)
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    TakeLockSql,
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
                    throw new ErasureLockNotTakenException(resource, e);
            }
        }
    }
}
