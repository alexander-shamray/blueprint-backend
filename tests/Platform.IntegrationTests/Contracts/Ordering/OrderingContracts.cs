using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using static Platform.IntegrationTests.Contracts.SampleValues;

namespace Platform.IntegrationTests.Contracts.Ordering;

/// <summary>Ordering's samples, the commands it accepts, and the members added to live contracts (ADR-028,
/// ADR-099).</summary>
internal sealed class OrderingContracts : ContractContext
{
    public override string Service => "Ordering";

    public override IReadOnlyDictionary<Type, Func<object>> Samples { get; } = new Dictionary<Type, Func<object>>
    {
        [typeof(OrderPlaced)] = () => new OrderPlaced
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            CustomerId = Customer,
            TotalAmount = 624.99m,
            AuthorisationAmount = 687.49m,
            SubtotalAmount = 624.99m,
            TaxAmount = 104.17m,
            PricesIncludeTax = true,
            DiscountAmount = 12.50m,
            ChargesAmount = 12.50m,
            Charges = [SamplePlacedCharge()],
            Currency = "EUR",
            Lines = [SamplePlaced()],
            ErasedUnder = [Request],
            PriceHeldUntil = Occurred.AddMinutes(15),
            PriceLimit = Occurred.AddMinutes(60),
            PaymentChannel = "cash"
        },
        [typeof(PlacedLine)] = () => SamplePlaced(),
        [typeof(OrderRepriced)] = () => new OrderRepriced
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Attempt = 2,
            TotalAmount = 649.99m,
            AuthorisationAmount = 714.99m,
            SubtotalAmount = 649.98m,
            DiscountAmount = 12.49m,
            ChargesAmount = 12.50m,
            TaxAmount = 108.33m,
            Currency = "EUR",
            PriceHeldUntil = Occurred.AddMinutes(30),
            Lines = [SampleRepriced()],
            ProposalId = Proposal,
            PreviousTotalAmount = 624.99m
        },
        [typeof(RepricedLine)] = () => SampleRepriced(),
        [typeof(OrderPriceHoldExtended)] = () => new OrderPriceHoldExtended
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Attempt = 1,
            PriceHeldUntil = Occurred.AddMinutes(30)
        },
        [typeof(OrderPricesMoved)] = () => new OrderPricesMoved
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Attempt = 1
        },
        [typeof(OrderPriceProposed)] = () => new OrderPriceProposed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            Attempt = 2,
            HeldTotalAmount = 624.99m,
            TotalAmount = 649.99m,
            HeldAuthorisationAmount = 687.49m,
            AuthorisationAmount = 714.99m,
            Currency = "EUR",
            ExpiresAt = Occurred.AddMinutes(10),
            Lines = [SampleProposedPrice()]
        },
        [typeof(ProposedPrice)] = () => SampleProposedPrice(),
        [typeof(OrderPriceProposalClosed)] = () => new OrderPriceProposalClosed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            Outcome = PriceProposalOutcomes.Unanswered
        },
        [typeof(OrderConfirmed)] = () => new OrderConfirmed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            CustomerId = Customer,
            TotalAmount = 624.99m,
            SubtotalAmount = 624.99m,
            TaxAmount = 104.17m,
            PricesIncludeTax = true,
            DiscountAmount = 12.50m,
            ChargesAmount = 12.50m,
            Charges = [SampleConfirmedCharge()],
            Currency = "EUR",
            Lines = [SampleConfirmed()],
            ErasedUnder = [Request]
        },
        [typeof(ConfirmedLine)] = () => SampleConfirmed(),
        [typeof(OrderPacked)] = () => new OrderPacked
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Revision = 0,
            TotalAmount = 624.99m,
            SubtotalAmount = 624.99m,
            TaxAmount = 104.17m,
            PricesIncludeTax = true,
            DiscountAmount = 12.50m,
            ChargesAmount = 12.50m,
            Charges = [SamplePackedCharge()],
            Currency = "EUR",
            Lines = [SamplePacked()],
            CustomerId = Customer,
            ErasedUnder = [Request],
            SupplementSequences = [1, 2]
        },
        [typeof(PackedLine)] = () => SamplePacked(),
        [typeof(OrderAmended)] = () => new OrderAmended
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Revision = 1,
            TotalAmount = 599.99m,
            SubtotalAmount = 599.99m,
            TaxAmount = 104.17m,
            PricesIncludeTax = true,
            DiscountAmount = 12.50m,
            ChargesAmount = 12.50m,
            Charges = [SampleAmendedCharge()],
            SupplementSequence = 1,
            Currency = "EUR",
            Lines = [SampleAmended()]
        },
        [typeof(AmendedLine)] = () => SampleAmended(),
        [typeof(OrderAmendmentProposed)] = () => new OrderAmendmentProposed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            TotalAmount = 599.99m,
            HeldAmount = 687.49m,
            SubtotalAmount = 599.99m,
            TaxAmount = 104.17m,
            PricesIncludeTax = true,
            DiscountAmount = 12.50m,
            ChargesAmount = 12.50m,
            Charges = [SampleProposedCharge()],
            Currency = "EUR",
            ExpiresAt = Occurred.AddMinutes(5),
            Lines = [SampleProposed()]
        },
        [typeof(ProposedLine)] = () => SampleProposed(),
        [typeof(PlacedCharge)] = () => SamplePlacedCharge(),
        [typeof(ConfirmedCharge)] = () => SampleConfirmedCharge(),
        [typeof(PackedCharge)] = () => SamplePackedCharge(),
        [typeof(PackedBatch)] = () => new PackedBatch("L2412-07", 1.2m),
        [typeof(AmendedCharge)] = () => SampleAmendedCharge(),
        [typeof(ProposedCharge)] = () => SampleProposedCharge(),
        [typeof(OrderAmendmentAccepted)] = () => new OrderAmendmentAccepted
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            TotalAmount = 599.99m,
            Currency = "EUR",
            SupplementAmount = 12.40m,
            SupplementSequence = 2,
            SupplementExpiresAt = Occurred.AddMinutes(5)
        },
        [typeof(OrderAmendmentClosed)] = () => new OrderAmendmentClosed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            Outcome = "expired",
            SupplementSequence = 2
        },
        [typeof(RegularPurchasesRunningOut)] = () => new RegularPurchasesRunningOut
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ReminderId = Correlation,
            CustomerId = Customer,
            ErasedUnder = [Request]
        },
        [typeof(OrderCancelled)] = () => new OrderCancelled
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            CustomerId = Customer,
            Reason = CancelReasons.PaymentTimeout,
            Origin = CancelOrigins.Workflow,
            ErasedUnder = [Request]
        },
        [typeof(CancelOrder)] = () => new CancelOrder(Order, CancelReasons.OutOfStock),
        [typeof(ConfirmOrder)] = () => new ConfirmOrder(Order, "psp_ref_9f21") { HeldAmount = 687.49m },
        [typeof(MarkOrderShipped)] = () => new MarkOrderShipped(Order, "TRK-99182"),
        [typeof(MarkOrderPacked)] = () => new MarkOrderPacked(Order),
        [typeof(CancelUnfilledOrder)] = () => new CancelUnfilledOrder(Order) { Revision = 1 },
        [typeof(AmendOrder)] = () => new AmendOrder(
            Order,
            Amendment,
            [new LineQuantity(Line, 1.2m) { LocationId = Location }])
        {
            Added = [new AddedLine(Product, 1.5m, Replaced) { LocationId = Location }]
        },
        [typeof(LineQuantity)] = () => new LineQuantity(Line, 1.2m) { LocationId = Location },
        [typeof(AddedLine)] = () => new AddedLine(Product, 1.5m, Replaced) { LocationId = Location },
        [typeof(FlagOrderForReview)] = () =>
            new FlagOrderForReview(Order, ReviewReasons.NotDespatched),
        [typeof(CheckHeldPrices)] = () => new CheckHeldPrices(Order, 1),
        [typeof(RepriceOrder)] = () => new RepriceOrder(Order, 2),
        [typeof(ExpirePriceWait)] = () => new ExpirePriceWait(Order, 1)
    };

    public override string[] AdditiveMembers =>
    [
        // Absent means published before the field existed, which §9.6's saga discards.
        "Common.Contracts.Ordering.V1.OrderCancelled.Origin",

        // Absent means published before the field existed, which a holder reads as erased under none (ADR-099).
        "Common.Contracts.Ordering.V1.OrderCancelled.ErasedUnder",

        // Absent means sent by a saga older than the field, which asked for the bound the order reads (ADR-315).
        "Common.Contracts.Ordering.V1.ConfirmOrder.HeldAmount",

        // Absent means sent by a picking service that puts nothing on an order the customer did not (ADR-334).
        "Common.Contracts.Ordering.V2.AmendOrder.Added",

        // Absent means sent by a picking service that does not say which revision it decided on (ADR-433).
        "Common.Contracts.Ordering.V2.CancelUnfilledOrder.Revision",

        // Absent means a line that was ordered, or one packed in place of nothing (ADR-334).
        "Common.Contracts.Ordering.V2.AmendedLine.ReplacesLineId",

        // Absent means a line nobody named a location for, or a member older than the line's (ADR-358).
        "Common.Contracts.Ordering.V2.PlacedLine.LocationId",
        "Common.Contracts.Ordering.V2.AmendedLine.LocationId",
        "Common.Contracts.Ordering.V2.PackedLine.LocationId",
        "Common.Contracts.Ordering.V2.AddedLine.LocationId",

        // Absent means the line stays where it is filled from (ADR-381).
        "Common.Contracts.Ordering.V2.LineQuantity.LocationId",

        // Absent means published before a packer could say which batches a line came from (ADR-359).
        "Common.Contracts.Ordering.V2.PackedLine.Batches",

        // Absent means published before an order knew its tax or a line its product's name (ADR-337).
        "Common.Contracts.Ordering.V2.OrderPlaced.SubtotalAmount",
        "Common.Contracts.Ordering.V2.OrderPlaced.TaxAmount",
        "Common.Contracts.Ordering.V2.OrderPlaced.PricesIncludeTax",
        "Common.Contracts.Ordering.V2.OrderConfirmed.SubtotalAmount",
        "Common.Contracts.Ordering.V2.OrderConfirmed.TaxAmount",
        "Common.Contracts.Ordering.V2.OrderConfirmed.PricesIncludeTax",
        "Common.Contracts.Ordering.V2.OrderPacked.SubtotalAmount",
        "Common.Contracts.Ordering.V2.OrderPacked.TaxAmount",
        "Common.Contracts.Ordering.V2.OrderPacked.PricesIncludeTax",
        "Common.Contracts.Ordering.V2.OrderAmended.SubtotalAmount",
        "Common.Contracts.Ordering.V2.OrderAmended.TaxAmount",
        "Common.Contracts.Ordering.V2.OrderAmended.PricesIncludeTax",
        "Common.Contracts.Ordering.V2.OrderAmendmentProposed.SubtotalAmount",
        "Common.Contracts.Ordering.V2.OrderAmendmentProposed.TaxAmount",
        "Common.Contracts.Ordering.V2.OrderAmendmentProposed.PricesIncludeTax",
        "Common.Contracts.Ordering.V2.PlacedLine.ProductName",
        "Common.Contracts.Ordering.V2.PlacedLine.TaxCategory",
        "Common.Contracts.Ordering.V2.PlacedLine.TaxRate",
        "Common.Contracts.Ordering.V2.PlacedLine.TaxAmount",
        "Common.Contracts.Ordering.V2.ConfirmedLine.ProductName",
        "Common.Contracts.Ordering.V2.ConfirmedLine.TaxCategory",
        "Common.Contracts.Ordering.V2.ConfirmedLine.TaxRate",
        "Common.Contracts.Ordering.V2.ConfirmedLine.TaxAmount",
        "Common.Contracts.Ordering.V2.PackedLine.ProductName",
        "Common.Contracts.Ordering.V2.PackedLine.TaxCategory",
        "Common.Contracts.Ordering.V2.PackedLine.TaxRate",
        "Common.Contracts.Ordering.V2.PackedLine.TaxAmount",
        "Common.Contracts.Ordering.V2.AmendedLine.ProductName",
        "Common.Contracts.Ordering.V2.AmendedLine.TaxCategory",
        "Common.Contracts.Ordering.V2.AmendedLine.TaxRate",
        "Common.Contracts.Ordering.V2.AmendedLine.TaxAmount",
        "Common.Contracts.Ordering.V2.ProposedLine.ProductName",
        "Common.Contracts.Ordering.V2.ProposedLine.TaxCategory",
        "Common.Contracts.Ordering.V2.ProposedLine.TaxRate",
        "Common.Contracts.Ordering.V2.ProposedLine.TaxAmount",

        // Absent means an amendment the first payment covers, or one published before supplements (ADR-372).
        "Common.Contracts.Ordering.V2.OrderAmendmentAccepted.SupplementAmount",
        "Common.Contracts.Ordering.V2.OrderAmendmentAccepted.SupplementSequence",
        "Common.Contracts.Ordering.V2.OrderAmendmentClosed.SupplementSequence",
        "Common.Contracts.Ordering.V2.OrderAmended.SupplementSequence",

        // Absent means what the two above it do, or that no publisher asked for a payment yet (ADR-379).
        "Common.Contracts.Ordering.V2.OrderAmendmentAccepted.SupplementExpiresAt",

        // Absent means published before a packing named its customer (ADR-366).
        "Common.Contracts.Ordering.V2.OrderPacked.CustomerId",

        // Absent means published before a packing named its supplements, so a reader waits for none (ADR-411).
        "Common.Contracts.Ordering.V2.OrderPacked.SupplementSequences",

        // Absent means published before an order had charges and discounts (ADR-339).
        "Common.Contracts.Ordering.V2.OrderPlaced.DiscountAmount",
        "Common.Contracts.Ordering.V2.OrderPlaced.ChargesAmount",
        "Common.Contracts.Ordering.V2.OrderPlaced.Charges",
        "Common.Contracts.Ordering.V2.OrderConfirmed.DiscountAmount",
        "Common.Contracts.Ordering.V2.OrderConfirmed.ChargesAmount",
        "Common.Contracts.Ordering.V2.OrderConfirmed.Charges",
        "Common.Contracts.Ordering.V2.OrderPacked.DiscountAmount",
        "Common.Contracts.Ordering.V2.OrderPacked.ChargesAmount",
        "Common.Contracts.Ordering.V2.OrderPacked.Charges",
        "Common.Contracts.Ordering.V2.OrderAmended.DiscountAmount",
        "Common.Contracts.Ordering.V2.OrderAmended.ChargesAmount",
        "Common.Contracts.Ordering.V2.OrderAmended.Charges",
        "Common.Contracts.Ordering.V2.OrderAmendmentProposed.DiscountAmount",
        "Common.Contracts.Ordering.V2.OrderAmendmentProposed.ChargesAmount",
        "Common.Contracts.Ordering.V2.OrderAmendmentProposed.Charges",
        "Common.Contracts.Ordering.V2.PlacedLine.DiscountAmount",
        "Common.Contracts.Ordering.V2.ConfirmedLine.DiscountAmount",
        "Common.Contracts.Ordering.V2.PackedLine.DiscountAmount",
        "Common.Contracts.Ordering.V2.AmendedLine.DiscountAmount",
        "Common.Contracts.Ordering.V2.ProposedLine.DiscountAmount",

        // Absent means an order whose price is held to no time, as every one was before a hold had an end.
        "Common.Contracts.Ordering.V2.OrderPlaced.PriceHeldUntil",
        "Common.Contracts.Ordering.V2.OrderPlaced.PriceLimit",

        // Absent means an order that asked for no channel, which Payments' default is for.
        "Common.Contracts.Ordering.V2.OrderPlaced.PaymentChannel",

        // Absent means a repricing nobody was asked about.
        "Common.Contracts.Ordering.V2.OrderRepriced.ProposalId",

        // Absent means the publisher did not say what the total was.
        "Common.Contracts.Ordering.V2.OrderRepriced.PreviousTotalAmount"
    ];

    public override Type[] CommandRoots =>
    [
        typeof(CancelOrder),
        typeof(ConfirmOrder),
        typeof(MarkOrderShipped),
        typeof(MarkOrderPacked),
        typeof(CancelUnfilledOrder),
        typeof(AmendOrder),
        typeof(FlagOrderForReview),
        typeof(CheckHeldPrices),
        typeof(RepriceOrder),
        typeof(ExpirePriceWait)
    ];

    public override Type[] JudgedPayloads => [typeof(LineQuantity), typeof(AddedLine)];   // AmendOrder reaches both

    public override Type[] EventPayloads =>
    [
        typeof(PlacedLine),         // OrderPlaced — exempt, only an event reaches it
        typeof(RepricedLine),       // OrderRepriced — the same
        typeof(ProposedPrice),      // OrderPriceProposed — the same
        typeof(ConfirmedLine),      // OrderConfirmed — the same
        typeof(PackedLine),         // OrderPacked — the same
        typeof(AmendedLine),        // OrderAmended — the same
        typeof(ProposedLine),       // OrderAmendmentProposed — the same
        typeof(PlacedCharge),
        typeof(ConfirmedCharge),
        typeof(PackedCharge),
        typeof(PackedBatch),
        typeof(AmendedCharge),
        typeof(ProposedCharge)
    ];

    public override (Type Contract, string Member)[] ApprovedCommandMembers =>
    [
        (typeof(CancelOrder), "OrderId"),
        (typeof(CancelOrder), "Reason"),
        (typeof(ConfirmOrder), "OrderId"),
        (typeof(ConfirmOrder), "PaymentReference"),
        (typeof(ConfirmOrder), "HeldAmount"),
        (typeof(MarkOrderShipped), "OrderId"),
        (typeof(MarkOrderShipped), "TrackingNumber"),
        (typeof(MarkOrderPacked), "OrderId"),
        (typeof(CheckHeldPrices), "OrderId"),
        (typeof(CheckHeldPrices), "Attempt"),
        (typeof(RepriceOrder), "OrderId"),
        (typeof(RepriceOrder), "Attempt"),
        (typeof(ExpirePriceWait), "OrderId"),
        (typeof(ExpirePriceWait), "Attempt"),
        (typeof(CancelUnfilledOrder), "OrderId"),
        (typeof(CancelUnfilledOrder), "Revision"),
        (typeof(AmendOrder), "OrderId"),
        (typeof(AmendOrder), "AmendmentId"),
        (typeof(AmendOrder), "Lines"),
        (typeof(AmendOrder), "Added"),
        (typeof(AddedLine), "ProductId"),
        (typeof(AddedLine), "Quantity"),
        (typeof(AddedLine), "ReplacesLineId"),
        (typeof(AddedLine), "LocationId"),
        (typeof(LineQuantity), "LineId"),
        (typeof(LineQuantity), "Quantity"),
        (typeof(LineQuantity), "LocationId"),
        (typeof(FlagOrderForReview), "OrderId"),
        (typeof(FlagOrderForReview), "Reason")
    ];

    private static PlacedCharge SamplePlacedCharge() => new("delivery", 12.50m, 2.50m, "standard", 0.2m, 1.67m);

    private static ConfirmedCharge SampleConfirmedCharge() => new("delivery", 12.50m, 2.50m, "standard", 0.2m, 1.67m);

    private static PackedCharge SamplePackedCharge() => new("delivery", 12.50m, 2.50m, "standard", 0.2m, 1.67m);

    private static AmendedCharge SampleAmendedCharge() => new("delivery", 12.50m, 2.50m, "standard", 0.2m, 1.67m);

    private static ProposedCharge SampleProposedCharge() => new("delivery", 12.50m, 2.50m, "standard", 0.2m, 1.67m);

    private static PlacedLine SamplePlaced() => new PlacedLine(Line, Product, "KGM", 1.25m, 499.99m)
    {
        ProductName = "Coffee beans",
        DiscountAmount = 10m,
        TaxCategory = "standard",
        TaxRate = 0.2m,
        TaxAmount = 104.17m
    };

    private static RepricedLine SampleRepriced() => new(Line, Product, 519.99m, 10m, 108.33m);

    private static ProposedPrice SampleProposedPrice() => new(Line, Product, 499.99m, 519.99m);

    private static ConfirmedLine SampleConfirmed() => new ConfirmedLine(Line, Product, "KGM", 1.25m, 499.99m)
    {
        ProductName = "Coffee beans",
        DiscountAmount = 10m,
        TaxCategory = "standard",
        TaxRate = 0.2m,
        TaxAmount = 104.17m
    };

    private static PackedLine SamplePacked() => new PackedLine(Line, Product, "KGM", 1.25m, 1.25m, 499.99m)
    {
        ProductName = "Coffee beans",
        DiscountAmount = 10m,
        TaxCategory = "standard",
        TaxRate = 0.2m,
        TaxAmount = 104.17m,
        Batches = [new PackedBatch("L2412-07", 1.2m)]
    };

    private static AmendedLine SampleAmended() => new AmendedLine(Line, Product, "KGM", 1.25m, 1.2m, 499.99m)
    {
        ReplacesLineId = Replaced,
        ProductName = "Coffee beans",
        DiscountAmount = 10m,
        TaxCategory = "standard",
        TaxRate = 0.2m,
        TaxAmount = 104.17m
    };

    private static ProposedLine SampleProposed() => new(Line, Product, "KGM", 1.25m, 1.2m, 499.99m, Replaced)
    {
        ProductName = "Coffee beans",
        DiscountAmount = 10m,
        TaxCategory = "standard",
        TaxRate = 0.2m,
        TaxAmount = 104.17m
    };
}
