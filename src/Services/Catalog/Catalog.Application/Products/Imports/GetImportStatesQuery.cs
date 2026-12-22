using Common.Application;

namespace Catalog.Application.Products.Imports;

/// <summary>What a seller's products hold of the members a source owns, by external identifier (ADR-362).</summary>
public sealed record GetImportStatesQuery(Guid SellerId, IReadOnlyList<string> ExternalIds)
    : IQuery<IReadOnlyDictionary<string, ImportState>>;
