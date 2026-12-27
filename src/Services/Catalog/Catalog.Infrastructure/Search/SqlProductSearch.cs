using System.Data;
using Catalog.Application.Products.GetProducts;
using Common.Application;
using Dapper;
using Microsoft.Extensions.Logging;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// ADR-306's search over this replica's <see cref="ProductSearchIndex"/>, which each search first brings up to date
/// with the products whose row version moved since the last read, below any transaction still open.
/// </summary>
public sealed class SqlProductSearch(IDbConnectionFactory connections, ILogger<ProductSearchIndex> log)
    : IProductSearch, IDisposable
{
    // The window is [Since, Upper): below MIN_ACTIVE_ROWVERSION no open transaction may yet commit, so a row there is
    // final. Whatever the search shows moves the product's row: a rename through ADR-075's stamp (ADR-304), a category
    // (ADR-309), a withdrawal, which never deletes (ADR-074), an operator's suspension (ADR-392). From zero the index
    // holds nothing to remove, so the read leaves out what the search does not find; later it comes with no name
    // (ADR-405).
    internal const string Delta =
        """
        DECLARE @Upper bigint = CAST(MIN_ACTIVE_ROWVERSION() AS bigint);

        SELECT
            Id            = p.Id,
            Searchable    = s.Searchable,
            Name          = CASE WHEN s.Searchable = 1 THEN p.Name ELSE N'' END,
            PublishedAt   = p.PublishedAt,
            CategoryId    = p.CategoryId,
            LocalisedName = l.Name
        FROM catalog.Products p
        CROSS APPLY (
            SELECT Searchable = CAST(
                CASE
                    WHEN p.WithdrawnAt IS NULL AND p.Status = 'Published' AND p.SuspendedByOperator = 0 THEN 1
                    ELSE 0
                END AS bit)) s
        LEFT JOIN catalog.ProductLocalisations l
            ON l.ProductId = p.Id
            AND s.Searchable = 1
        WHERE p.Version >= CAST(@Since AS binary(8))
            AND p.Version < CAST(@Upper AS binary(8))
            AND (@Since > 0 OR s.Searchable = 1);

        SELECT @Upper;
        """;

    private readonly ProductSearchIndex _index = new(log);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _begun;
    private long _finished;
    private long _since;

    /// <summary>How many products this replica's index holds.</summary>
    public int Count => _index.Count;

    public async Task<ProductSearchResult> FindAsync(string search, CancellationToken ct)
    {
        await RefreshAsync(ct);
        return _index.Find(search, ct);
    }

    public async Task<IReadOnlyList<string>> SuggestAsync(string prefix, int limit, CancellationToken ct)
    {
        await RefreshAsync(ct);
        return _index.Suggest(prefix, limit, ct);
    }

    /// <summary>Reads what changed since the last read, unless one begun after this call has finished.</summary>
    /// <remarks>The first read is every product the search finds, which <see cref="ProductSearchWarmUp"/> takes.</remarks>
    public async Task RefreshAsync(CancellationToken ct)
    {
        long arrived = Volatile.Read(ref _begun);
        await _gate.WaitAsync(ct);
        try
        {
            if (_finished > arrived)
                return;

            long read = Interlocked.Increment(ref _begun);
            using IDbConnection connection = connections.Create();
            using SqlMapper.GridReader grid = await connection.QueryMultipleAsync(
                new CommandDefinition(Delta, new { Since = _since }, cancellationToken: ct));
            List<Row> rows = [.. await grid.ReadAsync<Row>()];
            long upper = await grid.ReadSingleAsync<long>();

            _index.Apply(rows.GroupBy(r => r.Id).Select(Names));
            _since = upper;
            _finished = read;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _index.Dispose();
        _gate.Dispose();
    }

    // A product's rows differ only in their localised name, ordered here so every replica cuts the same words.
    private static ProductNames Names(IGrouping<Guid, Row> rows)
    {
        Row product = rows.First();
        return new ProductNames(
            new ProductMatch(product.Id, product.Name, product.PublishedAt, product.CategoryId),
            product.Searchable,
            [product.Name, .. rows.Select(r => r.LocalisedName).OfType<string>().Order(StringComparer.Ordinal)]);
    }

    // In the statement's column order, for Dapper's positional mapping.
    private sealed record Row(
        Guid Id,
        bool Searchable,
        string Name,
        DateTimeOffset PublishedAt,
        Guid? CategoryId,
        string? LocalisedName);
}
