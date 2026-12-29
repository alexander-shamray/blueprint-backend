using System.Globalization;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Domain.Carts;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>Every <see cref="Error"/> the service returns is built here, so <c>Code</c> is a closed set.</summary>
/// <remarks><c>Code</c> is a metric dimension, so no id or count goes in one (§10.5).</remarks>
public static class OrderErrors
{
    /// <summary>The members a refused code's problem carries, and a cart's <c>problem</c> with it (§10.5).</summary>
    public const string RefusedCodeMember = "refusedCode";

    public const string ReasonMember = "reason";

    public static readonly Error NotFound =
        Error.NotFound("order.not_found", "No order with that id.");

    /// <summary>For <c>Delivered</c> as well as <c>Shipped</c>; one code, being a §9.8 dimension.</summary>
    public static readonly Error AlreadyShipped =
        Error.Rule(
            "order.already_shipped",
            "An order that has already shipped cannot be cancelled; raise a return instead.");

    /// <summary>A fault time may fix: stock and payment arrive on separate endpoints, so this can come first.</summary>
    public static readonly Error StockNotConfirmed =
        Error.Unavailable("order.stock_not_confirmed", "Stock reservation has not been recorded yet.");

    public static readonly Error NotAwaitingPayment =
        Error.Rule("order.not_awaiting_payment", "The order is not awaiting payment.");

    /// <summary><see cref="StockNotConfirmed"/> one state later: the confirming command is still in flight.</summary>
    public static readonly Error NotConfirmed =
        Error.Unavailable("order.not_confirmed", "The order has not been confirmed yet.");

    public static readonly Error NotShippable =
        Error.Rule("order.not_shippable", "The order is not in a state that can be shipped.");

    public static readonly Error NotPackable =
        Error.Rule("order.not_packable", "The order is not in a state that can be packed.");

    public static readonly Error NotAmendable =
        Error.Rule("order.not_amendable", "Only a confirmed order can be amended.");

    /// <summary>Its content is final, so a picking service no longer says what was found of it (ADR-394).</summary>
    public static readonly Error NotUnfilled =
        Error.Rule("order.not_unfilled", "Only a confirmed order can be cancelled as unfilled.");

    /// <summary>The sender decided on a revision the order is not at, and decides again on its lines as they are now
    /// (ADR-433).</summary>
    public static readonly Error MovedOn =
        Error.Rule("order.moved_on", "The order has been amended since the sender last followed it.");

    /// <summary>An unknown or repeated line, a quantity off its unit, every line at zero, a total above the amount
    /// held (ADR-319), or a product the customer refused at checkout (ADR-334).</summary>
    public static Error AmendmentRefused(string why) => Error.Rule("order.amendment_refused", why);

    public static readonly Error LineNotFound =
        Error.NotFound("order.line_not_found", "The order has no line with that id.");

    /// <summary>A batch named twice, a quantity off the line's unit, or more than the line holds (ADR-359).</summary>
    public static Error BatchesRefused(string why) => Error.Rule("order.batches_refused", why);

    /// <summary>The order stands still while its customer is asked (ADR-335).</summary>
    public static readonly Error ProposalOpen =
        Error.Rule("order.proposal_open", "A proposal is waiting for the customer's answer or payment.");

    public static readonly Error ProposalNotFound =
        Error.NotFound("order.proposal_not_found", "The order has no proposal with that id.");

    /// <summary>Answered otherwise, withdrawn, expired or cancelled; whoever comes second is told so.</summary>
    public static readonly Error ProposalClosed =
        Error.Rule("order.proposal_closed", "The proposal is no longer open.");

    public static readonly Error NotClaimable =
        Error.Rule("order.not_claimable", "Only a confirmed order can be claimed for packing.");

    /// <summary>The caller never took the order, gave it up, or let the claim lapse (ADR-330).</summary>
    public static readonly Error NotClaimed =
        Error.Rule("order.not_claimed", "Claim the order before packing it.");

    public static readonly Error ClaimedByAnother =
        Error.Rule("order.claimed_by_another", "Another packer holds the order.");

    public static readonly Error NotAwaitingStock =
        Error.Rule("order.not_awaiting_stock", "The order is not awaiting stock.");

    // 422 like ProductsUnavailable: well-formed, but beyond what OrderAmounts.Ceiling can record. A placement is
    // judged on the amount to authorise, never below its total (ADR-315), and a proposal on its own total (ADR-379).
    public static readonly Error TotalBeyondCeiling =
        Error.Rule(
            "order.total_beyond_ceiling",
            "The most the order may be charged is beyond what this service can record.");

    // 422, not 400: the request was well-formed and the validator passed it.
    // The products are unpriceable, which is a fact about this service's state
    // and not something the caller phrased wrongly.
    public static Error ProductsUnavailable(IReadOnlyList<ProductId> missing) =>
        Error.Rule(
            "order.products_unavailable",
            $"No price for {missing.Count} product(s): {Named(missing)}.",
            Products(missing));

    // 422 for the same reason: the step is the product's, which the validator cannot see (ADR-311).
    public static Error QuantitiesOffStep(IReadOnlyList<ProductId> offStep) =>
        Error.Rule(
            "order.quantity_off_step",
            $"{offStep.Count} product(s) ordered in a quantity that is not a multiple of the product's step: " +
            $"{Named(offStep)}.",
            Products(offStep));

    // 422 again: the quantity is on the step, but too small to cost one minor unit of the currency (ADR-311).
    public static Error QuantitiesBelowMinorUnit(IReadOnlyList<ProductId> costless) =>
        Error.Rule(
            "order.quantity_below_minor_unit",
            $"{costless.Count} product(s) ordered in a quantity too small to cost anything: {Named(costless)}.",
            Products(costless));

    /// <summary>The customer's own text back to them, so they can tell which of several it was.</summary>
    public static Error CodeUnknown(string code) =>
        Error.Rule("order.code_unknown", $"The code {code} is not known.") with { Texts = [Refused(code)] };

    /// <summary>The pricing service's own reason, an open code a client may have words for (ADR-347).</summary>
    public static Error CodeRefused(string code, string reason) =>
        Error.Rule("order.code_refused", $"The code {code} cannot be used: {reason}.") with
        {
            Texts = [Refused(code), new ErrorText(ReasonMember, reason)]
        };

    /// <summary>Retryable, since a guess would charge what nobody agreed to (ADR-347).</summary>
    public static readonly Error PricingUnavailable =
        Error.Unavailable("order.pricing_unavailable", "The order cannot be priced now. Try again shortly.");

    /// <summary>A cart may have no destination yet, and the pricing service's protocol requires one (ADR-349).
    /// </summary>
    public static readonly Error DestinationNeeded =
        Error.Rule("order.destination_needed", "Say where it is going to see what is charged beside the goods.");

    /// <summary>The deployment charges for delivery, and has not said what in this currency (ADR-345).</summary>
    public static readonly Error DeliveryUnpriced =
        Error.Rule("order.delivery_unpriced", "No delivery charge is set for that currency.");

    /// <summary>Carries both figures, so a client can show them before it quotes again (ADR-345).</summary>
    public static Error TotalChanged(Money total, Money upperBound) =>
        Error.Rule(
            "order.total_changed",
            $"The order now costs {Written(total)}, and at most {Written(upperBound)}.");

    /// <summary>The order's own bound, so a full cart can still be ordered (ADR-045).</summary>
    public static readonly Error CartFull =
        Error.Rule("cart.full", $"A cart cannot hold more than {OrderLimits.MaxLines} products.");

    /// <summary>A change of a visitor's cart under a token that names none, for any reason (ADR-350).</summary>
    public static readonly Error VisitorCartNotFound =
        Error.NotFound("cart.not_found", "No cart has that token. Open another.");

    public static readonly Error CartEmpty =
        Error.Rule("cart.empty", "There is nothing in the cart to share.");

    /// <summary>Asked before a copy takes the place of what its customer gathered themselves (ADR-355).</summary>
    public static readonly Error CartNotEmpty =
        Error.Rule("cart.not_empty", "The cart has products in it. Say whether the copy may replace them.");

    public static readonly Error CartNotACopy =
        Error.Rule("cart.not_a_copy", "The cart is no copy of a shared one, so nobody is waiting for it.");

    public static readonly Error CartOtherCopy =
        Error.Rule("cart.other_copy", "The cart is a copy of another shared cart than the one the link names.");

    /// <summary>For a token that never named one and for one whose cart is gone alike (ADR-355).</summary>
    public static readonly Error SharedCartNotFound =
        Error.NotFound("shared_cart.not_found", "No shared cart has that link.");

    public static readonly Error SharedCartExpired =
        Error.NotFound("shared_cart.expired", "The link has expired. Ask for another.");

    public static readonly Error SharedCartOwn =
        Error.Rule("shared_cart.own", "You shared this cart yourself, so there is no copy to take.");

    public static readonly Error ReturnedCartNotFound =
        Error.NotFound("returned_cart.not_found", "No returned cart has that id.");

    /// <summary>Says each line the request and the cart differ in, as the cart now has it (ADR-349).</summary>
    public static Error CartChanged(long version, IReadOnlyList<PlaceOrderItem> ordered, IReadOnlyList<CartLine> held)
    {
        Dictionary<Guid, decimal> had =
            ordered.GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        Dictionary<Guid, decimal> has = held.ToDictionary(l => l.Product.Value, l => l.Quantity);

        string[] changes =
        [
            .. has.Where(l => !had.ContainsKey(l.Key)).Select(l => $"{l.Key} was added at {Written(l.Value)}"),
            .. had.Where(i => !has.ContainsKey(i.Key)).Select(i => $"{i.Key} was removed"),
            .. has.Where(l => had.TryGetValue(l.Key, out decimal quantity) && quantity != l.Value)
                .Select(l => $"{l.Key} is now at {Written(l.Value)}")
        ];

        return Error.Rule(
            "order.cart_changed",
            $"The cart is now at version {version}: " +
            (changes.Length > 0 ? string.Join(", ", changes) : "its lines are the order's") + ".");
    }

    private static ErrorText Refused(string code) => new(RefusedCodeMember, code);

    /// <summary>So whoever reads a refusal can tell which lines it is about (§10.5).</summary>
    private static string Named(IReadOnlyList<ProductId> products) =>
        string.Join(", ", products.Select(p => p.Value));

    /// <summary><see cref="Named"/> for a client, which marks the lines without reading the detail (§10.5).</summary>
    private static ErrorIds Products(IReadOnlyList<ProductId> products) =>
        new("products", [.. products.Select(p => p.Value)]);

    private static string Written(decimal quantity) => quantity.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Every place the currency has, whatever scale the amount arrived at (ADR-067).</summary>
    private static string Written(Money money) =>
        money.Amount.ToString("F" + CurrencyMinorUnits.Of(money.Currency), CultureInfo.InvariantCulture) +
        " " + money.Currency;
}
