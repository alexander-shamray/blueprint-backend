// Removed with: Ordering
namespace Web.Bff.Orders;

/// <summary>An amount with its currency, as the server computed it; the client never computes (E.6.10).</summary>
public sealed record Money(decimal Amount, string Currency);

/// <summary>Each rank step's instant, keyed by name so a client never draws by position (E.6.10).</summary>
public sealed record OrderTimeline(
    DateTimeOffset? Placed,
    DateTimeOffset? Confirmed,
    DateTimeOffset? Dispatched,
    DateTimeOffset? Delivered,
    DateTimeOffset? Cancelled);

/// <summary>One line as the list carries it; the name resolves on read, null before Catalog's event (E.6.10).</summary>
public sealed record OrderLineSummary(Guid ProductId, string? ProductName, Money LineTotal);

/// <summary>One order as both routes carry it (E.6.10, ADR-051).</summary>
/// <param name="Total">Null, and <paramref name="Lines"/> empty, while the order has no stored currency.</param>
/// <param name="AsOf">The BFF's clock at the row's last write: when it learned, not that nothing followed.</param>
public sealed record OrderSummary(
    Guid OrderId,
    string Status,
    OrderTimeline Timeline,
    bool Refunded,
    DateTimeOffset? RefundedAt,
    bool Cancellable,
    Money? Total,
    IReadOnlyList<OrderLineSummary> Lines,
    DateTimeOffset AsOf);

/// <summary>One line as the detail carries it: what was asked for, and what it holds now (E.6.10).</summary>
/// <param name="LineId">What a refund names the line by (ADR-361); null where the row cannot say.</param>
/// <param name="LineTotal">At the unit price, before <paramref name="Discount"/> and any tax added to it.</param>
/// <param name="OrderedQuantity">Null where the row cannot say, as <paramref name="Unit"/> is (ADR-329).</param>
/// <param name="TaxRate">From zero to one; null where the row cannot say, as the two before it are.</param>
public sealed record OrderLineDetail(
    Guid? LineId,
    Guid ProductId,
    string? ProductName,
    Money LineTotal,
    decimal Quantity,
    Money UnitPrice,
    string? Unit,
    decimal? OrderedQuantity,
    Money? Discount,
    Money? Tax,
    decimal? TaxRate);

/// <summary>An amount the order costs beside its lines (E.6.10).</summary>
/// <param name="Kind">Ordering's open code for what it is, such as <c>delivery</c> or <c>tip</c>.</param>
/// <param name="Amount">Before <paramref name="Discount"/>, as a line's total is.</param>
public sealed record ChargeFacts(string Kind, Money Amount, Money Discount, Money Tax, decimal TaxRate);

/// <summary>What the total is made of, as Ordering added it up; the client only shows it (ADR-341).</summary>
/// <param name="Discount">Off the lines and the charges together, a positive amount.</param>
/// <param name="Tax">Already in the prices where <paramref name="PricesIncludeTax"/>, and added to them else.</param>
public sealed record BreakdownFacts(
    Money Subtotal,
    Money Discount,
    Money ChargesTotal,
    Money Tax,
    bool PricesIncludeTax,
    IReadOnlyList<ChargeFacts> Charges);

/// <summary>The payment outcome there is to give; a decline has none, and the status says so (E.6.10).</summary>
public sealed record PaymentFacts(DateTimeOffset? AuthorisedAt, Money? Amount, Money? RefundedAmount);

/// <summary>What a payment waits on its customer to do, without the value, which Payments alone serves.</summary>
/// <param name="ExpiresAt">The provider's; after it Payments' action read answers 404 (ADR-235, ADR-248).</param>
public sealed record PaymentActionFacts(string Kind, DateTimeOffset ExpiresAt);

/// <summary>Shipping's two milestones, and the number a buyer takes to the carrier when stored (E.6.10).</summary>
public sealed record ShipmentFacts(string? TrackingNumber, DateTimeOffset? DispatchedAt, DateTimeOffset? DeliveredAt);

/// <summary>One line the proposal would change, as it would stand (E.6.10).</summary>
/// <param name="CurrentQuantity">What the order holds of it now: zero on a line the proposal would add.</param>
/// <param name="ReplacesProductId">The product it is offered in place of, if any.</param>
public sealed record ProposalLine(
    Guid ProductId,
    string? ProductName,
    string? Unit,
    decimal CurrentQuantity,
    decimal Quantity,
    Money UnitPrice,
    Money LineTotal,
    Guid? ReplacesProductId);

/// <summary>What the buyer accepted and has yet to pay for; how is Payments' to say, at its action read (ADR-379).
/// </summary>
/// <param name="Sequence">Which of the order's payments that read is asked about (ADR-372).</param>
/// <param name="ExpiresAt">When the proposal closes unless it is paid.</param>
public sealed record ProposalPayment(Money Amount, int Sequence, DateTimeOffset? ExpiresAt);

/// <summary>An amendment waiting on the buyer, which Ordering's accept and decline routes answer (ADR-335).</summary>
/// <param name="Total">What the order would come to, its unchanged lines included.</param>
/// <param name="Payment">Null while it waits for their answer; there, the answer was yes.</param>
public sealed record ProposalFacts(
    Guid ProposalId,
    Money Total,
    DateTimeOffset ProposedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ProposalLine> Lines,
    ProposalPayment? Payment);

/// <summary>One line whose unit price the proposal would change (ADR-416).</summary>
public sealed record ProposedPriceFacts(Guid LineId, Guid ProductId, Money HeldUnitPrice, Money UnitPrice);

/// <summary>A new price waiting on the buyer once the held one lapsed, apart from an amendment's
/// <see cref="ProposalFacts"/>: an unanswered one cancels the order (ADR-416).</summary>
/// <param name="HeldAuthorisation">The most they may be charged today; <c>Authorisation</c>, if they accept.</param>
/// <param name="Lines">Empty where only a discount, a charge or a tax moved the total.</param>
public sealed record PriceProposalFacts(
    Guid ProposalId,
    Money HeldTotal,
    Money Total,
    Money HeldAuthorisation,
    Money Authorisation,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ProposedPriceFacts> Lines);

/// <summary>One order as the detail route carries it: the summary's members and what it adds (E.6.10).</summary>
/// <param name="AuthorisationAmount">The most they may be charged, but for a supplement (ADR-315, ADR-379).</param>
/// <param name="PackedAt">Null until the content is final; no status, since the status vocabulary is closed.</param>
/// <param name="Breakdown">Null where the row cannot say what makes up the total it shows (ADR-341).</param>
/// <param name="ReceiptIssuedAt">When its newest receipt was issued; Receipts answers what they say (ADR-366).</param>
public sealed record OrderDetail(
    Guid OrderId,
    string Status,
    OrderTimeline Timeline,
    bool Refunded,
    DateTimeOffset? RefundedAt,
    bool Cancellable,
    Money? Total,
    IReadOnlyList<OrderLineDetail> Lines,
    DateTimeOffset AsOf,
    PaymentFacts? Payment,
    ShipmentFacts? Shipment,
    PaymentActionFacts? PaymentAction,
    Money? AuthorisationAmount,
    DateTimeOffset? PackedAt,
    ProposalFacts? Proposal,
    BreakdownFacts? Breakdown,
    DateTimeOffset? ReceiptIssuedAt,
    DateTimeOffset? PriceHeldUntil,
    PriceProposalFacts? PriceProposal);
