using Receipts.Application.Fiscal;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Api.Tests;

/// <summary>An order of 90 packed and paid, and what is put to a fiscal channel for it.</summary>
internal static class FiscalSamples
{
    internal const string Payment = "pay-1";
    internal const string Channel = "card";

    internal static readonly DateTimeOffset At = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    internal static PackedContent Content(string product = "Apples", string currency = "EUR") =>
        new(
            currency,
            Total: 90m,
            Subtotal: 92m,
            DiscountTotal: 7m,
            ChargesTotal: 5m,
            TaxTotal: 15m,
            PricesIncludeTax: true,
            [
                new PackedLine(
                    Guid.CreateVersion7(),
                    Guid.CreateVersion7(),
                    product,
                    "KGM",
                    1.25m,
                    73.60m,
                    7m,
                    "standard",
                    0.2m,
                    14.17m)
            ],
            [new PackedCharge("delivery", 5m, 0m, "standard", 0.2m, 0.83m)]);

    internal static FiscalRequest Sale(string product = "Apples", string currency = "EUR")
    {
        (OrderRecord order, Receipt sale) = Paid(product, currency);

        return new FiscalRequest(sale, null, order.StatedOn(sale), []);
    }

    internal static FiscalRequest Refund(decimal amount, decimal? ofTheLine = null)
    {
        (OrderRecord order, _) = Paid("Apples", "EUR");
        RefundLine[] lines =
            ofTheLine is { } quantity ? [new RefundLine(order.Lines[0].LineId, quantity, amount)] : [];
        Receipt refund = order
            .Return(new Refund(Guid.CreateVersion7(), Payment, amount, "EUR", At, Channel, lines), At)
            .Single();

        return new FiscalRequest(refund, "fsc-sale", order.StatedOn(refund), order.ReturnedOn(refund)!);
    }

    private static (OrderRecord Order, Receipt Sale) Paid(string product, string currency)
    {
        OrderRecord order = new(OrderId.New());
        order.Pack(Content(product, currency), At, At);

        return (order, order.Take(new Capture(Payment, 90m, currency, At, Channel), At).Single());
    }
}
