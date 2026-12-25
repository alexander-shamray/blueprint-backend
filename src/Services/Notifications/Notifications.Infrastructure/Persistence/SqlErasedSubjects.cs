using System.Data;
using Common.Application;
using Common.Domain;
using Dapper;
using Notifications.Application.Privacy;

namespace Notifications.Infrastructure.Persistence;

/// <summary>Answers from the subject's key, and tries the audit rows' salted hashes only where it must
/// (ADR-390).</summary>
/// <remarks>On its own connection, after the intake's unit has committed. Bounded by the request's close and never
/// by the order's age, since the owner anonymises on its own clock (ADR-092, ADR-139). A row is skipped too when
/// the order names its request as one it was placed after (ADR-099).</remarks>
internal sealed class SqlErasedSubjects(IDbConnectionFactory connections) : IErasedSubjects
{
    // The rows with no key first: a reissue gives such a row its key, and read the other way round one committing
    // between the two reads is missed by both.
    private const string UnkeyedAndKeySql =
        """
        SELECT RequestId, SubjectHash
        FROM notifications.PersonalDataErasures
        WHERE SubjectKeyed = 0
            AND (ClosedAt IS NULL OR ClosedAt > @Since);

        SELECT Keyed = COUNT(*)
        FROM notifications.ErasedSubjectKeys
        WHERE SubjectKey = @SubjectKey;
        """;

    private const string ErasuresSql =
        """
        SELECT RequestId, SubjectHash
        FROM notifications.PersonalDataErasures
        WHERE ClosedAt IS NULL
            OR ClosedAt > @Since;
        """;

    private sealed record Row(Guid RequestId, string SubjectHash);

    public async Task<bool> IsErasedAsync(
        Guid subjectId,
        IReadOnlyCollection<Guid> placedAfter,
        DateTimeOffset sourcedAt,
        CancellationToken ct)
    {
        DateTimeOffset since = PersonalDataErasure.AskedSince(sourcedAt);
        using IDbConnection connection = connections.Create();

        bool keyed;

        await using (SqlMapper.GridReader answers = await connection.QueryMultipleAsync(
            new CommandDefinition(
                UnkeyedAndKeySql,
                new
                {
                    Since = since,
                    SubjectKey = new DbString
                    {
                        Value = ErasedSubjectKeyRow.KeyOf(subjectId),
                        IsAnsi = true,
                        IsFixedLength = true,
                        Length = 64
                    }
                },
                cancellationToken: ct)))
        {
            IEnumerable<Row> unkeyed = await answers.ReadAsync<Row>();
            keyed = await answers.ReadSingleAsync<int>() > 0;

            if (AnyNames(unkeyed, subjectId, placedAfter))
                return true;
        }

        if (!keyed)
            return false;

        // Every request counts, so the key is the whole answer.
        if (since == DateTimeOffset.MinValue && placedAfter.Count == 0)
            return true;

        // Only an erased subject gets here: which of their requests it was is in the rows alone.
        IEnumerable<Row> rows = await connection.QueryAsync<Row>(
            new CommandDefinition(ErasuresSql, new { Since = since }, cancellationToken: ct));

        return AnyNames(rows, subjectId, placedAfter);
    }

    private static bool AnyNames(IEnumerable<Row> rows, Guid subjectId, IReadOnlyCollection<Guid> placedAfter) =>
        rows.Any(r =>
            !placedAfter.Contains(r.RequestId) &&
            PersonalDataErasure.HashSubject(r.RequestId, subjectId) == r.SubjectHash.Trim());
}
