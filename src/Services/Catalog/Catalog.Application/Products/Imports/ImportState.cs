namespace Catalog.Application.Products.Imports;

/// <summary>One product's members that a source owns, and the two an answer carries.</summary>
public sealed record ImportState(
    string ExternalId,
    Guid ProductId,
    int MinimumRemainingShelfLifeDays,
    string? AccountingName,
    string Unit,
    bool SuspendedBySource,
    bool Withdrawn,
    decimal? Amount,
    string? Currency)
{
    /// <summary>An init member and not a parameter, since Dapper builds the row through the constructor.</summary>
    public IReadOnlyList<string> Barcodes { get; init; } = [];

    internal ImportedProduct Unchanged() => new(ImportOutcome.Unchanged, ProductId, MinimumRemainingShelfLifeDays);
}
