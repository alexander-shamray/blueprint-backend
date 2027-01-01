using System.Data;
using Common.Domain;
using Dapper;

namespace Web.Bff.Privacy;

/// <summary>Answers from the audit rows alone: the hash is salted by its request, so each row is tried in
/// turn.</summary>
/// <remarks>Bounded by the request's close and never by the age of what is asked about, which the owner's clock does
/// not follow (ADR-092, ADR-139).</remarks>
internal static class ErasureRequests
{
    private const string ErasuresSql =
        """
        SELECT RequestId, SubjectHash
        FROM bff.PersonalDataErasures
        WHERE ClosedAt IS NULL
            OR ClosedAt > @Since;
        """;

    private sealed record Row(Guid RequestId, string SubjectHash);

    /// <summary>The requests whose audit row names the subject; read in the caller's own unit.</summary>
    internal static async Task<IReadOnlyList<Guid>> RequestsNamingAsync(
        IDbConnection connection,
        IDbTransaction? transaction,
        Guid subjectId,
        DateTimeOffset sourcedAt,
        CancellationToken ct)
    {
        IEnumerable<Row> rows = await connection.QueryAsync<Row>(
            new CommandDefinition(
                ErasuresSql,
                new { Since = PersonalDataErasure.AskedSince(sourcedAt) },
                transaction,
                cancellationToken: ct));

        return
        [
            .. rows
                .Where(r => PersonalDataErasure.HashSubject(r.RequestId, subjectId) == r.SubjectHash.Trim())
                .Select(r => r.RequestId)
        ];
    }
}
