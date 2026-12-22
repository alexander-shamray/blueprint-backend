using Catalog.Application.Products.Imports;
using Common.Application;

namespace Catalog.Application.Products.ImportPrices;

/// <summary>One record of an import, in the transaction of the one product it prices (§6.3).</summary>
public sealed record ImportPriceCommand(Guid SellerId, PriceRecord Record) : ICommand<Result<ImportedProduct>>;
