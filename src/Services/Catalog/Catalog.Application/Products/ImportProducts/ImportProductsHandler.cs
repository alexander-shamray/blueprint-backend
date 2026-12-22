using Catalog.Application.Products.Imports;
using Common.Application;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>Has each record imported by a command of its own, so one refused leaves the rest applied.</summary>
public sealed class ImportProductsHandler(IDispatcher dispatcher)
    : ICommandHandler<ImportProductsCommand, Result<ImportResult>>
{
    // Records is non-null by the validator, which runs before any handler (§6.3).
    public Task<Result<ImportResult>> HandleAsync(ImportProductsCommand command, CancellationToken ct) =>
        ImportBatch.RunAsync(
            dispatcher,
            command.SellerId,
            command.Records!,
            record => record.ExternalId,
            (record, state) => record.IsHeld(state),
            record => dispatcher.SendAsync(new ImportProductCommand(command.SellerId, record), ct),
            ct);
}
