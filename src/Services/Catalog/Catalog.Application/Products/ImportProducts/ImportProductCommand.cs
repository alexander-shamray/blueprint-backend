using Catalog.Application.Products.Imports;
using Common.Application;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>One record of an import, in the transaction of the one product it is about (§6.3).</summary>
public sealed record ImportProductCommand(Guid SellerId, ProductRecord Record) : ICommand<Result<ImportedProduct>>;
