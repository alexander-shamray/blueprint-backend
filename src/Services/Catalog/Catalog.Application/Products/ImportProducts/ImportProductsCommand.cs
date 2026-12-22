using Catalog.Application.Products.Imports;
using Common.Application;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>One page of the products an external system owns, for the seller they belong to (ADR-362).</summary>
/// <param name="SellerId">Named, since the caller is a service and sells nothing itself.</param>
public sealed record ImportProductsCommand(Guid SellerId, IReadOnlyList<ProductRecord>? Records)
    : ICommand<Result<ImportResult>>, ISpansUnitsOfWork;
