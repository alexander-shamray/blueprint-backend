using Common.Application;

namespace Catalog.Application.Products.Imports;

/// <param name="Records">One answer per record of the call, in the call's order.</param>
public sealed record ImportResult(IReadOnlyList<ImportAnswer> Records);

/// <param name="Outcome">An <see cref="ImportOutcome"/>'s name.</param>
/// <param name="ProductId">Null where the record is refused, or names a product deleted before it was known.</param>
/// <param name="MinimumRemainingShelfLifeDays">What a stock import's sender takes from an expiry (ADR-332).</param>
/// <param name="Reason">A <see cref="ProductErrors"/> code, for the sender's journal; null unless refused.</param>
public sealed record ImportAnswer(
    string ExternalId,
    string Outcome,
    Guid? ProductId,
    int? MinimumRemainingShelfLifeDays,
    string? Reason,
    string? Message)
{
    internal static ImportAnswer Of(string externalId, Result<ImportedProduct> imported) =>
        imported.IsFailure
            ? new ImportAnswer(
                externalId,
                nameof(ImportOutcome.Refused),
                null,
                null,
                imported.Error.Code,
                imported.Error.Description)
            : new ImportAnswer(
                externalId,
                imported.Value.Outcome.ToString(),
                imported.Value.ProductId,
                imported.Value.MinimumRemainingShelfLifeDays,
                null,
                null);
}
