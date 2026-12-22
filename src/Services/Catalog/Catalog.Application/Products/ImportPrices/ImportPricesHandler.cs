using Catalog.Application.Products.Imports;
using Common.Application;

namespace Catalog.Application.Products.ImportPrices;

/// <summary>Has each record imported by a command of its own, as a product import does.</summary>
public sealed class ImportPricesHandler(IDispatcher dispatcher)
    : ICommandHandler<ImportPricesCommand, Result<ImportResult>>
{
    // Records is non-null by the validator, which runs before any handler (§6.3).
    public Task<Result<ImportResult>> HandleAsync(ImportPricesCommand command, CancellationToken ct) =>
        ImportBatch.RunAsync(
            dispatcher,
            command.SellerId,
            command.Records!,
            record => record.ExternalId,
            (record, state) => record.IsHeld(state),
            record => dispatcher.SendAsync(new ImportPriceCommand(command.SellerId, record), ct),
            ct);
}
