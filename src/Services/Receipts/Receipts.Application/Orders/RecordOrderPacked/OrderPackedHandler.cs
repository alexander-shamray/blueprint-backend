using Common.Application;
using Common.Contracts.Ordering.V2;
using Receipts.Application.Orders.EndErasedOrder;
using Receipts.Application.Privacy;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordOrderPacked;

/// <summary>§3.2's subscription: a packed order's content is final, which is what its sale receipt states.</summary>
/// <remarks>
/// Whether its customer was erased is asked after the record's unit commits, so an erasure at any moment finds the
/// record or is seen (ADR-097).
/// </remarks>
public sealed class OrderPackedHandler(IDispatcher dispatcher, IErasedSubjects erased)
    : IIntegrationEventHandler<OrderPacked>
{
    public async Task HandleAsync(OrderPacked integrationEvent, CancellationToken ct)
    {
        await dispatcher.SendAsync(
            new RecordOrderPackedCommand(
                integrationEvent.OrderId,
                ToContent(integrationEvent),
                integrationEvent.OccurredAt,
                integrationEvent.CustomerId,
                integrationEvent.ErasedUnder,
                integrationEvent.SupplementSequences),
            ct);

        if (integrationEvent.CustomerId is { } customer &&
            await erased.IsErasedAsync(customer, integrationEvent.ErasedUnder, integrationEvent.OccurredAt, ct))
        {
            await dispatcher.SendAsync(new EndErasedOrderCommand(integrationEvent.OrderId, customer), ct);
        }
    }

    private static PackedContent ToContent(OrderPacked packed) =>
        new(
            packed.Currency,
            packed.TotalAmount,
            packed.SubtotalAmount,
            packed.DiscountAmount,
            packed.ChargesAmount,
            packed.TaxAmount,
            packed.PricesIncludeTax,
            [
                .. packed.Lines.Select(l => new Domain.Orders.PackedLine(
                    l.LineId,
                    l.ProductId,
                    l.ProductName,
                    l.Unit,
                    l.Quantity,
                    l.UnitPrice,
                    l.DiscountAmount,
                    l.TaxCategory,
                    l.TaxRate,
                    l.TaxAmount))
            ],
            [
                .. (packed.Charges ?? []).Select(c => new Domain.Orders.PackedCharge(
                    c.Kind,
                    c.Amount,
                    c.DiscountAmount,
                    c.TaxCategory,
                    c.TaxRate,
                    c.TaxAmount))
            ]);
}
