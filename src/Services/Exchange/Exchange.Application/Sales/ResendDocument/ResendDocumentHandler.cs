using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.ResendDocument;

/// <summary>Under the location's next number, since the source keeps the old one refused (ADR-367).</summary>
public sealed class ResendDocumentHandler(
    ISaleOrderRepository orders,
    ISaleLanes lanes,
    ISoldProducts products,
    TimeProvider clock)
    : ICommandHandler<ResendDocumentCommand, Result<ResentDocument>>
{
    public async Task<Result<ResentDocument>> HandleAsync(ResendDocumentCommand command, CancellationToken ct)
    {
        DocumentId id = new(command.DocumentId);
        if (await orders.FindByDocumentForUpdateAsync(id, ct) is not { } order)
            return Result.Failure<ResentDocument>(SaleErrors.DocumentNotFound);

        SaleDocument refused = order.Get(id);

        // Asked twice, it is answered with what the first made.
        if (refused.ReplacedBy is { } replacement)
            return Result.Success(Answer(order.Get(replacement)));

        if (refused.State is not DocumentState.Refused)
            return Result.Failure<ResentDocument>(SaleErrors.NotRefused);

        Guid[] sold = [.. refused.Content.Lines.Select(line => line.ProductId).Distinct()];
        IReadOnlyDictionary<Guid, string> externalIds = await products.ExternalIdsAsync(sold, ct);
        if (externalIds.Count < sold.Length)
            return Result.Failure<ResentDocument>(SaleErrors.ProductUnknown);

        long number = await lanes.NextNumberAsync(refused.LocationId, code: null, ct);

        return Result.Success(Answer(order.Resend(id, number, externalIds, clock.GetUtcNow())));
    }

    private static ResentDocument Answer(SaleDocument document) => new(document.Id.Value, document.Number);
}
