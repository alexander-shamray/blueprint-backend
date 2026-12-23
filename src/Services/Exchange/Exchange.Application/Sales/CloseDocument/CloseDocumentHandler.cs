using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.CloseDocument;

/// <summary>A closed document settles with its location's first figures read after the close (ADR-370).</summary>
public sealed class CloseDocumentHandler(ISaleOrderRepository orders, TimeProvider clock)
    : ICommandHandler<CloseDocumentCommand, Result>
{
    public async Task<Result> HandleAsync(CloseDocumentCommand command, CancellationToken ct)
    {
        DocumentId id = new(command.DocumentId);
        if (await orders.FindByDocumentForUpdateAsync(id, ct) is not { } order)
            return Result.Failure(SaleErrors.DocumentNotFound);

        return order.Close(id, clock.GetUtcNow()) ? Result.Success() : Result.Failure(SaleErrors.NotRefused);
    }
}
