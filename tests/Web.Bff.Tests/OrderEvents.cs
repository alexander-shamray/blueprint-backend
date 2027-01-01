// Removed with: Ordering
using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;

namespace Web.Bff.Tests;

/// <summary>ADR-051's events, each with a fresh message id, as their publishers write them.</summary>
internal static class OrderEvents
{
    public const decimal Total = 59.97m;

    /// <summary>Above the total, as an order with a line that may grow holds it (ADR-315).</summary>
    public const decimal AuthorisationAmount = 65.97m;

    public const string Currency = "GBP";

    public const string TrackingNumber = "SIM-4F2A9C";

    public static readonly Guid Lamp = Guid.Parse("0192f1b0-0000-7000-8000-00000000a1a1");

    /// <summary>The id Ordering gave the order's one line, which every event of it repeats.</summary>
    public static readonly Guid LampLine = Guid.Parse("0192f1b0-0000-7000-8000-00000000b2b2");

    public static OrderPlaced Placed(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        IReadOnlyList<Guid>? erasedUnder = null,
        decimal quantity = 3,
        string unit = "C62") =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = Total,
            AuthorisationAmount = AuthorisationAmount,
            Currency = Currency,
            Lines = [new PlacedLine(LampLine, Lamp, unit, quantity, 19.99m)],
            ErasedUnder = erasedUnder ?? []
        };

    /// <summary>The placement with what its total is made of: five off the lamps, and a delivery charge.</summary>
    public static OrderPlaced PlacedInParts(Guid order, Guid customer, DateTimeOffset at) =>
        Placed(order, customer, at) with
        {
            TotalAmount = 59.47m,
            SubtotalAmount = Total,
            DiscountAmount = 5m,
            ChargesAmount = 4.50m,
            TaxAmount = 9.91m,
            PricesIncludeTax = true,
            Charges = [new PlacedCharge("delivery", 4.50m, 0m, "standard", 0.2m, 0.75m)],
            Lines =
            [
                new PlacedLine(LampLine, Lamp, "C62", 3, 19.99m)
                {
                    DiscountAmount = 5m,
                    TaxCategory = "standard",
                    TaxRate = 0.2m,
                    TaxAmount = 9.16m
                }
            ]
        };

    public static OrderConfirmed Confirmed(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        IReadOnlyList<ConfirmedLine>? lines = null,
        IReadOnlyList<Guid>? erasedUnder = null,
        decimal quantity = 3) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = Total,
            Currency = Currency,
            Lines = lines ?? [new ConfirmedLine(LampLine, Lamp, "C62", quantity, 19.99m)],
            ErasedUnder = erasedUnder ?? []
        };

    /// <summary>The order's one line packed to <paramref name="quantity"/>, at the total that gives.</summary>
    public static OrderAmended Amended(Guid order, DateTimeOffset at, int revision = 1, decimal quantity = 2) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            Revision = revision,
            TotalAmount = quantity * 19.99m,
            Currency = Currency,
            Lines = [new AmendedLine(LampLine, Lamp, "C62", 3, quantity, 19.99m)]
        };

    public static OrderPacked Packed(Guid order, DateTimeOffset at, int revision = 0, decimal quantity = 3) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            Revision = revision,
            TotalAmount = quantity * 19.99m,
            Currency = Currency,
            Lines = [new PackedLine(LampLine, Lamp, "C62", 3, quantity, 19.99m)],
            ErasedUnder = []
        };

    /// <summary>The order's one line taken down to two, for the buyer to agree to.</summary>
    public static OrderAmendmentProposed Proposed(Guid order, Guid proposal, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            ProposalId = proposal,
            TotalAmount = 39.98m,
            HeldAmount = AuthorisationAmount,
            Currency = Currency,
            ExpiresAt = at.AddMinutes(5),
            Lines = [new ProposedLine(LampLine, Lamp, "C62", 3, 2, 19.99m, null)]
        };

    public static OrderAmendmentAccepted ProposalAccepted(Guid order, Guid proposal, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            ProposalId = proposal,
            TotalAmount = 39.98m,
            Currency = Currency
        };

    public static OrderAmendmentClosed ProposalClosed(Guid order, Guid proposal, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            ProposalId = proposal,
            Outcome = "expired"
        };

    /// <summary>The one price proposal these events are about, whose id is unique within its order.</summary>
    public static readonly Guid PriceProposal = Guid.Parse("0192f1b0-0000-7000-8000-00000000c3c3");

    public static OrderPriceHoldExtended PriceHoldExtended(Guid order, DateTimeOffset at, DateTimeOffset until) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            Attempt = 1,
            PriceHeldUntil = until
        };

    /// <summary>The lamps at five more each, for the buyer to agree to.</summary>
    public static OrderPriceProposed PriceProposed(Guid order, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            ProposalId = PriceProposal,
            Attempt = 2,
            HeldTotalAmount = 59.47m,
            TotalAmount = 73.47m,
            HeldAuthorisationAmount = AuthorisationAmount,
            AuthorisationAmount = 80m,
            Currency = Currency,
            ExpiresAt = at.AddMinutes(5),
            Lines = [new ProposedPrice(LampLine, Lamp, 19.99m, 24.99m)]
        };

    public static OrderPriceProposalClosed PriceProposalClosed(
        Guid order,
        DateTimeOffset at,
        string outcome = PriceProposalOutcomes.Accepted) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            ProposalId = PriceProposal,
            Outcome = outcome
        };

    /// <summary><see cref="PlacedInParts"/> at what <see cref="PriceProposed"/> proposed.</summary>
    public static OrderRepriced Repriced(Guid order, DateTimeOffset at, int attempt = 2) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            Attempt = attempt,
            TotalAmount = 73.47m,
            AuthorisationAmount = 80m,
            SubtotalAmount = 74.97m,
            DiscountAmount = 6m,
            ChargesAmount = 4.50m,
            TaxAmount = 12.25m,
            Currency = Currency,
            PriceHeldUntil = at.AddMinutes(30),
            Lines = [new RepricedLine(LampLine, Lamp, 24.99m, 6m, 11.50m)],
            ProposalId = PriceProposal
        };

    public static OrderCancelled Cancelled(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        string reason = CancelReasons.CustomerRequest,
        string? origin = CancelOrigins.User,
        IReadOnlyList<Guid>? erasedUnder = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            Reason = reason,
            Origin = origin,
            ErasedUnder = erasedUnder
        };

    public static PaymentAuthorised Authorised(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        Reference = "pay_ref_zz",
        Amount = Total,
        Currency = Currency
    };

    public static PaymentActionRequired ActionRequired(Guid order, DateTimeOffset at, string kind = "redirect") =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            Kind = kind,
            ExpiresAt = at.AddMinutes(15)
        };

    public static PaymentCaptured Captured(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        Reference = "pay_ref_zz",
        Amount = Total,
        Currency = Currency
    };

    /// <summary>With no <paramref name="refund"/>, as the version before ADR-258 published it.</summary>
    public static PaymentRefunded Refunded(
        Guid order,
        DateTimeOffset at,
        Guid? refund = null,
        decimal? amount = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            RefundId = refund,
            Reference = "pay_ref_zz",
            Amount = amount ?? Total,
            Currency = Currency
        };

    public static ShipmentDispatched Dispatched(
        Guid order,
        DateTimeOffset at,
        string trackingNumber = TrackingNumber) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            TrackingNumber = trackingNumber
        };

    public static ShipmentDelivered Delivered(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        TrackingNumber = TrackingNumber
    };

    public static ReceiptIssued ReceiptIssued(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        ReceiptId = Guid.CreateVersion7(),
        Kind = ReceiptKinds.Sale
    };

    public static ProductPublished Published(Guid product, string name, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = product,
        OccurredAt = at,
        ProductId = product,
        Name = name,
        ThumbnailUrl = null,
        Amount = 19.99m,
        Currency = Currency
    };

    public static ProductRenamed Renamed(
        Guid product,
        string name,
        DateTimeOffset at,
        IReadOnlyDictionary<string, string>? names = null) => new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = product,
            OccurredAt = at,
            ProductId = product,
            Name = name,
            Names = names ?? new Dictionary<string, string>()
        };
}
