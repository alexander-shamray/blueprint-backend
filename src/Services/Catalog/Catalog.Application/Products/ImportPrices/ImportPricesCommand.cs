using Catalog.Application.Products.Imports;
using Common.Application;

namespace Catalog.Application.Products.ImportPrices;

/// <summary>One page of the prices an external system owns, for the seller of their products (ADR-362).</summary>
/// <param name="SellerId">Named, as a product import's is.</param>
public sealed record ImportPricesCommand(Guid SellerId, IReadOnlyList<PriceRecord>? Records)
    : ICommand<Result<ImportResult>>, ISpansUnitsOfWork;
