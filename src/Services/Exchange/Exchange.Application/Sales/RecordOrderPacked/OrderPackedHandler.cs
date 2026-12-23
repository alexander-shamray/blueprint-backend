using Common.Application;
using Common.Contracts.Ordering.V2;
using Exchange.Application.Flows;
using Exchange.Domain.Sales;
using PackedLine = Exchange.Domain.Sales.PackedLine;

namespace Exchange.Application.Sales.RecordOrderPacked;

/// <summary>§3.2's subscription: a packed order's content is final, which is what the source is told of it.</summary>
/// <remarks>Its customer is not read, so this service holds nobody's data (§11.7, ADR-370).</remarks>
public sealed class OrderPackedHandler(IDispatcher dispatcher, ExchangeSwitch exchange)
    : IIntegrationEventHandler<OrderPacked>
{
    public async Task HandleAsync(OrderPacked integrationEvent, CancellationToken ct)
    {
        if (exchange.On)
        {
            await dispatcher.SendAsync(
                new RecordOrderPackedCommand(new OrderId(integrationEvent.OrderId), ToSale(integrationEvent)),
                ct);
        }
    }

    private static PackedSale ToSale(OrderPacked packed) =>
        new(
            packed.OccurredAt,
            packed.Currency,
            packed.PricesIncludeTax,
            [
                .. packed.Lines.Select(l => new PackedLine(
                    l.ProductId,
                    l.LocationId,
                    l.Unit,
                    l.Quantity,
                    l.UnitPrice,
                    l.DiscountAmount ?? 0m,
                    Tax(l.TaxCategory, l.TaxRate, l.TaxAmount),
                    [.. (l.Batches ?? []).Select(b => new TakenBatch(b.Code, b.Quantity))]))
            ],
            [
                .. (packed.Charges ?? []).Select(c => new SaleCharge(
                    c.Kind,
                    c.Amount,
                    c.DiscountAmount,
                    Tax(c.TaxCategory, c.TaxRate, c.TaxAmount)))
            ]);

    private static SaleTax? Tax(string? category, decimal? rate, decimal? amount) =>
        category is null ? null : new SaleTax(category, rate ?? 0m, amount ?? 0m);
}
