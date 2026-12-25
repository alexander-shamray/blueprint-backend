using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Notifications.Application.Privacy;

namespace Notifications.Infrastructure.Persistence;

internal sealed class PersonalDataErasureRepository(NotificationsDbContext db) : IPersonalDataErasureRepository
{
    public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
        db.PersonalDataErasures.FirstOrDefaultAsync(e => e.Id == requestId, ct);

    public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) =>
        db.PersonalDataErasures.AnyAsync(e => e.Id == requestId && e.ClosedAt != null, ct);

    // The hash is salted by its request (ADR-092), so each row is tried in turn, as Ordering's placement does.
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

    // Read and then added: the erasure's first statement holds the subject's range to the commit, so two requests for
    // one subject do not both find it absent.
    public async Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct)
    {
        string key = ErasedSubjectKeyRow.KeyOf(subjectId);

        if (!await db.Set<ErasedSubjectKeyRow>().AnyAsync(r => r.SubjectKey == key, ct))
            db.Add(new ErasedSubjectKeyRow { SubjectKey = key });

        db.Entry(erasure).Property<bool>(SubjectKeyedConfiguration.SubjectKeyed).CurrentValue = true;
    }
}
