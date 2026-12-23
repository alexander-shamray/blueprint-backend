using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.WriteDocuments;

/// <summary>One document for each location another system counts, each under its location's next number (ADR-370).
/// </summary>
public sealed class WriteDocumentsHandler(
    ISaleOrderRepository orders,
    ISaleLanes lanes,
    ISoldProducts products,
    TimeProvider clock)
    : ICommandHandler<WriteDocumentsCommand, Result>
{
    public async Task<Result> HandleAsync(WriteDocumentsCommand command, CancellationToken ct)
    {
        SaleOrder order = await orders.GetOrAddForUpdateAsync(command.Order, ct);

        // Another host wrote them, or the order was cancelled, since this one was chosen.
        if (order.Packed is not { } sale)
            return Result.Success();

        Dictionary<Guid, string> codes = command.Counted.ToDictionary(l => l.LocationId, l => l.Code);
        List<(Guid LocationId, long Number)> numbers = [];
        foreach (Guid location in order.FilledFrom(codes.Keys.ToHashSet()))
            numbers.Add((location, await lanes.NextNumberAsync(location, codes[location], ct)));

        IReadOnlyDictionary<Guid, string> externalIds =
            await products.ExternalIdsAsync([.. sale.Lines.Select(line => line.ProductId).Distinct()], ct);
        order.Write(numbers, externalIds, clock.GetUtcNow());

        return Result.Success();
    }
}
