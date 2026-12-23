using System.Net.Http.Json;
using Exchange.Application.Neighbours;

namespace Exchange.Infrastructure.Neighbours;

/// <summary>Inventory's import routes (ADR-332, ADR-368).</summary>
internal sealed class HttpStockImports(HttpClient http) : IStockImports
{
    private const string Route = "v1/inventory/imports";

    /// <summary>The stock source this service feeds, as Inventory's answer spells it.</summary>
    private const string External = "External";

    private sealed record Location(Guid LocationId, string Code, string StockSource, DateTimeOffset? StockAsOf);

    private sealed record Call(
        Guid LocationId,
        string Kind,
        Guid ReadId,
        bool Last,
        IReadOnlyList<StockImport> Records,
        DateTimeOffset? AsOf);

    private sealed record Answers(IReadOnlyList<RefusedStock> Refused);

    public async Task<IReadOnlyList<ExternalLocation>> GetExternalLocationsAsync(CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync($"{Route}/locations", ct);
        Location[] locations = await ServiceAnswers.ReadAsync<Location[]>(response, ct);

        return
        [
            .. locations
                .Where(l => l.StockSource == External)
                .Select(l => new ExternalLocation(l.LocationId, l.Code, l.StockAsOf is not null))
        ];
    }

    // No order is settled by a figure yet: this service writes no sale down, so there is none it could name (ADR-368).
    public async Task<IReadOnlyList<RefusedStock>> ImportAsync(StockImportPage page, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            $"{Route}/stock",
            new Call(
                page.LocationId,
                page.Snapshot ? "Snapshot" : "Changes",
                page.ReadId,
                page.AsOf is not null,
                page.Records,
                page.AsOf),
            ct);

        return (await ServiceAnswers.ReadAsync<Answers>(response, ct)).Refused;
    }
}
