using System.Net;
using System.Net.Http.Json;
using Exchange.Application.Neighbours;

namespace Exchange.Infrastructure.Neighbours;

/// <summary>Catalog's import routes, for the one seller this deployment imports for (ADR-362).</summary>
internal sealed class HttpCatalogImports(HttpClient http, ImportSeller seller) : ICatalogImports
{
    private const string Route = "v1/catalog/imports";

    /// <summary>The outcomes Catalog answers a record with, which §4.3 lets no assembly read off its enum.</summary>
    private const string Refused = "Refused";

    private const string Unchanged = "Unchanged";

    private static readonly string[] Outcomes = ["Created", "Updated", Unchanged, Refused];

    private sealed record Call<T>(Guid SellerId, IReadOnlyList<T> Records);

    private sealed record Answers(IReadOnlyList<Answer> Records);

    private sealed record Answer(
        string ExternalId,
        string Outcome,
        Guid? ProductId,
        int? MinimumRemainingShelfLifeDays,
        string? Reason,
        string? Message);

    private sealed record Bound(Guid ProductId, int MinimumRemainingShelfLifeDays);

    public Task<IReadOnlyList<ImportAnswer>> ImportProductsAsync(
        IReadOnlyList<ProductImport> records,
        CancellationToken ct) =>
        ImportAsync($"{Route}/products", records, record => record.ExternalId, ct);

    public Task<IReadOnlyList<ImportAnswer>> ImportPricesAsync(
        IReadOnlyList<PriceImport> records,
        CancellationToken ct) =>
        ImportAsync($"{Route}/prices", records, record => record.ExternalId, ct);

    public async Task<KnownProduct?> FindProductAsync(string externalId, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync(
            $"{Route}/products?sellerId={seller.Id}&externalId={Uri.EscapeDataString(externalId)}",
            ct);
        if (response.StatusCode is HttpStatusCode.NotFound)
            return null;

        Bound bound = await ServiceAnswers.ReadAsync<Bound>(response, ct);
        return new KnownProduct(externalId, bound.ProductId, bound.MinimumRemainingShelfLifeDays);
    }

    private async Task<IReadOnlyList<ImportAnswer>> ImportAsync<T>(
        string route,
        IReadOnlyList<T> records,
        Func<T, string> externalIdOf,
        CancellationToken ct)
    {
        using HttpResponseMessage response =
            await http.PostAsJsonAsync(route, new Call<T>(seller.Id, records), ct);
        Answers answers = await ServiceAnswers.ReadAsync<Answers>(response, ct);

        // Paired by position, so an answer for another record would journal the wrong product.
        if (!answers.Records.Select(answer => answer.ExternalId).SequenceEqual(records.Select(externalIdOf)) ||
            answers.Records.Any(answer => !Outcomes.Contains(answer.Outcome)))
        {
            throw new InvalidOperationException("Catalog's answers are not to the records it was sent.");
        }

        return [.. answers.Records.Select(Read)];
    }

    private static ImportAnswer Read(Answer answer) =>
        new(
            answer.Outcome is not (Unchanged or Refused),
            answer is { ProductId: { } id, MinimumRemainingShelfLifeDays: { } margin }
                ? new KnownProduct(answer.ExternalId, id, margin)
                : null,
            answer.Outcome is Refused
                ? new RefusalReason(answer.Reason ?? "catalog.refused", answer.Message)
                : null);
}
