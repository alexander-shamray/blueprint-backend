// Removed with: Ordering
using System.Text.Json;
using Common.Domain;

namespace Web.Bff.Orders;

/// <summary>E.6.10's wire shape from the projection's rows: every rule the response states, and no query.</summary>
public static class OrderView
{
    public static OrderSummary Summary(OrderReadRow row, IReadOnlyList<OrderLineReadRow> lines)
    {
        string status = StatusOf(row);

        return new OrderSummary(
            row.OrderId,
            status,
            TimelineOf(row),
            row.RefundedAt is not null,
            row.RefundedAt,
            IsCancellable(status),
            TotalOf(row),
            [.. Priced(row, lines).Select(l => new OrderLineSummary(l.ProductId, l.ProductName, LineTotal(l, row)))],
            row.AsOf);
    }

    public static OrderDetail Detail(
        OrderReadRow row,
        IReadOnlyList<OrderLineReadRow> lines,
        IReadOnlyList<OrderProposalReadRow> proposal,
        OrderPriceProposalReadRow? price)
    {
        string status = StatusOf(row);
        bool unpaid = WaitsOnPayment(row, status);

        return new OrderDetail(
            row.OrderId,
            status,
            TimelineOf(row),
            row.RefundedAt is not null,
            row.RefundedAt,
            IsCancellable(status),
            TotalOf(row),
            [
                .. Priced(row, lines).Select(l =>
                    new OrderLineDetail(
                        l.LineId,
                        l.ProductId,
                        l.ProductName,
                        LineTotal(l, row),
                        l.Quantity,
                        new Money(l.UnitPrice, row.Currency!),
                        l.Unit,
                        OrderedOf(l, row),
                        l.DiscountAmount is { } discount ? new Money(discount, row.Currency!) : null,
                        l.TaxAmount is { } tax ? new Money(tax, row.Currency!) : null,
                        l.TaxRate))
            ],
            row.AsOf,
            PaymentOf(row),
            ShipmentOf(row),
            unpaid ? ActionOf(row) : null,
            row.AuthorisationAmount is { } authorisation ? new Money(authorisation, row.Currency!) : null,
            row.PackedAt,
            ProposalOf(proposal),
            BreakdownOf(row),
            row.ReceiptIssuedAt,
            unpaid ? row.PriceHeldUntil : null,
            unpaid ? PriceProposalOf(price) : null);
    }

    /// <summary><c>Order.Cancel</c>'s rule from a projection that lags it: a hint, not an authority (§10.7).</summary>
    public static bool IsCancellable(string status) =>
        status is BuyerStatuses.Placed or BuyerStatuses.Confirmed;

    private static string StatusOf(OrderReadRow row) =>
        BuyerStatus.Of(
            new OrderSteps(
                row.PlacedAt,
                row.ConfirmedAt,
                row.DispatchedAt,
                row.DeliveredAt,
                row.CancelledAt,
                row.CancelOutcome)) ??
        throw new InvalidOperationException(
            $"Order {row.OrderId} is owned and has no step. Only the three Ordering events set a " +
            "customer, and each sets its own step in the same statement (ADR-051), so this row " +
            "was written by something other than the projection's handlers.");

    private static OrderTimeline TimelineOf(OrderReadRow row) =>
        new(row.PlacedAt, row.ConfirmedAt, row.DispatchedAt, row.DeliveredAt, row.CancelledAt);

    private static Money? TotalOf(OrderReadRow row) =>
        row.Currency is null ? null : new Money(row.TotalAmount!.Value, row.Currency);

    // Lines and the currency commit together, but the read takes two snapshots, so lines met first wait for it.
    private static IEnumerable<OrderLineReadRow> Priced(OrderReadRow row, IReadOnlyList<OrderLineReadRow> lines) =>
        row.Currency is null ? [] : lines.OrderBy(l => l.LineNumber);

    private static Money LineTotal(OrderLineReadRow line, OrderReadRow row) =>
        new(LineAmount.Of(line.UnitPrice, line.Quantity, row.Currency!), row.Currency!);

    // A line the release before wrote kept no ordered quantity; with no amendment since, it is the quantity (ADR-329).
    private static decimal? OrderedOf(OrderLineReadRow line, OrderReadRow row) =>
        line.OrderedQuantity ?? (row.Revision is null ? line.Quantity : null);

    // A replica of the release before takes an amendment and leaves this column, so parts of another revision than the
    // row's are not shown beside its total (ADR-341).
    private static BreakdownFacts? BreakdownOf(OrderReadRow row)
    {
        if (row is not { Breakdown: { } json, Currency: { } currency } ||
            JsonSerializer.Deserialize<StoredBreakdown>(json) is not { } stored ||
            stored.Revision != row.Revision)
            return null;

        // An amendment's parts are whole; under a re-pricing alone the placement's charges stand (ADR-416).
        if (row is { Revision: null, Repricing: { } repriced } &&
            JsonSerializer.Deserialize<StoredRepricing>(repriced) is { } priced)
        {
            stored = stored with
            {
                Subtotal = priced.Subtotal,
                Discount = priced.Discount,
                Charges = priced.Charges,
                Tax = priced.Tax
            };
        }
        else if (stored.Total is { } total && total != row.TotalAmount)
        {
            // A placement's, beside the total of a confirmation whose re-pricing is still on its way (ADR-416).
            return null;
        }

        return new BreakdownFacts(
            new Money(stored.Subtotal, currency),
            new Money(stored.Discount, currency),
            new Money(stored.Charges, currency),
            new Money(stored.Tax, currency),
            stored.PricesIncludeTax,
            [
                .. stored.ChargeLines.Select(c =>
                    new ChargeFacts(
                        c.Kind,
                        new Money(c.Amount, currency),
                        new Money(c.Discount, currency),
                        new Money(c.Tax, currency),
                        c.TaxRate))
            ]);
    }

    private static PaymentFacts? PaymentOf(OrderReadRow row) =>
        row.PaymentCurrency is null
            ? null
            : new PaymentFacts(
                row.AuthorisedAt,
                row.AuthorisedAmount is { } authorised ? new Money(authorised, row.PaymentCurrency) : null,
                row.RefundedAmount is { } refunded ? new Money(refunded, row.PaymentCurrency) : null);

    // An authorisation or any later step means nothing is left to pay, so no price is held and none is proposed.
    private static bool WaitsOnPayment(OrderReadRow row, string status) =>
        row.AuthorisedAt is null && status == BuyerStatuses.Placed;

    private static PaymentActionFacts? ActionOf(OrderReadRow row) =>
        row.PaymentActionKind is null
            ? null
            : new PaymentActionFacts(row.PaymentActionKind, row.PaymentActionExpiresAt!.Value);

    private static PriceProposalFacts? PriceProposalOf(OrderPriceProposalReadRow? price) =>
        price is null
            ? null
            : new PriceProposalFacts(
                price.ProposalId,
                new Money(price.HeldTotalAmount, price.Currency),
                new Money(price.TotalAmount, price.Currency),
                new Money(price.HeldAuthorisationAmount, price.Currency),
                new Money(price.AuthorisationAmount, price.Currency),
                price.ExpiresAt,
                [
                    .. JsonSerializer.Deserialize<StoredProposedPrice[]>(price.Lines)!.Select(l =>
                        new ProposedPriceFacts(
                            l.LineId,
                            l.ProductId,
                            new Money(l.HeldUnitPrice, price.Currency),
                            new Money(l.UnitPrice, price.Currency)))
                ]);

    private static ProposalFacts? ProposalOf(IReadOnlyList<OrderProposalReadRow> lines) =>
        lines.Count == 0
            ? null
            : new ProposalFacts(
                lines[0].ProposalId,
                new Money(lines[0].TotalAmount, lines[0].Currency),
                lines[0].ProposedAt,
                lines[0].ExpiresAt,
                [
                    .. lines.OrderBy(l => l.LineNumber).Select(l =>
                        new ProposalLine(
                            l.ProductId,
                            l.ProductName,
                            l.Unit,
                            l.CurrentQuantity,
                            l.Quantity,
                            new Money(l.UnitPrice, l.Currency),
                            new Money(LineAmount.Of(l.UnitPrice, l.Quantity, l.Currency), l.Currency),
                            l.ReplacesProductId))
                ],
                lines[0] is { SupplementAmount: { } amount, SupplementSequence: { } sequence } awaited
                    ? new ProposalPayment(new Money(amount, awaited.Currency), sequence, awaited.PaymentExpiresAt)
                    : null);

    private static ShipmentFacts? ShipmentOf(OrderReadRow row) =>
        (row.DispatchedAt ?? row.DeliveredAt) is null
            ? null
            : new ShipmentFacts(row.TrackingNumber, row.DispatchedAt, row.DeliveredAt);
}
