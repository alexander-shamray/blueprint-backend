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
            Currency = "EUR",
            Lines = [new PlacedLine(Line, Product, "KGM", 1.25m, 499.99m)],
            ErasedUnder = [Request]
        },
        [typeof(PlacedLine)] = () => new PlacedLine(Line, Product, "KGM", 1.25m, 499.99m),
        [typeof(OrderConfirmed)] = () => new OrderConfirmed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            CustomerId = Customer,
            TotalAmount = 624.99m,
            Currency = "EUR",
            Lines = [new ConfirmedLine(Line, Product, "KGM", 1.25m, 499.99m)],
            ErasedUnder = [Request]
        },
        [typeof(ConfirmedLine)] = () => new ConfirmedLine(Line, Product, "KGM", 1.25m, 499.99m),
        [typeof(OrderPacked)] = () => new OrderPacked
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Revision = 0,
            TotalAmount = 624.99m,
            Currency = "EUR",
            Lines = [new PackedLine(Line, Product, "KGM", 1.25m, 1.25m, 499.99m)],
            ErasedUnder = [Request]
        },
        [typeof(PackedLine)] = () => new PackedLine(Line, Product, "KGM", 1.25m, 1.25m, 499.99m),
        [typeof(OrderAmended)] = () => new OrderAmended
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Revision = 1,
            TotalAmount = 599.99m,
            Currency = "EUR",
            Lines = [new AmendedLine(Line, Product, "KGM", 1.25m, 1.2m, 499.99m) { ReplacesLineId = Replaced }]
        },
        [typeof(AmendedLine)] = () =>
            new AmendedLine(Line, Product, "KGM", 1.25m, 1.2m, 499.99m) { ReplacesLineId = Replaced },
        [typeof(OrderAmendmentProposed)] = () => new OrderAmendmentProposed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            TotalAmount = 599.99m,
            HeldAmount = 687.49m,
            Currency = "EUR",
            ExpiresAt = Occurred.AddMinutes(5),
            Lines = [new ProposedLine(Line, Product, "KGM", 1.25m, 1.2m, 499.99m, Replaced)]
        },
        [typeof(ProposedLine)] = () => new ProposedLine(Line, Product, "KGM", 1.25m, 1.2m, 499.99m, Replaced),
        [typeof(OrderAmendmentAccepted)] = () => new OrderAmendmentAccepted
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            TotalAmount = 599.99m,
            Currency = "EUR"
        },
        [typeof(OrderAmendmentClosed)] = () => new OrderAmendmentClosed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ProposalId = Proposal,
            Outcome = "expired"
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
        [typeof(AmendOrder)] = () => new AmendOrder(Order, Amendment, [new LineQuantity(Line, 1.2m)])
        {
            Added = [new AddedLine(Product, 1.5m, Replaced)]
        },
        [typeof(LineQuantity)] = () => new LineQuantity(Line, 1.2m),
        [typeof(AddedLine)] = () => new AddedLine(Product, 1.5m, Replaced),
        [typeof(FlagOrderForReview)] = () =>
            new FlagOrderForReview(Order, ReviewReasons.NotDespatched)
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

        // Absent means a line that was ordered, or one packed in place of nothing (ADR-334).
        "Common.Contracts.Ordering.V2.AmendedLine.ReplacesLineId"
    ];

    public override Type[] CommandRoots =>
    [
        typeof(CancelOrder),
        typeof(ConfirmOrder),
        typeof(MarkOrderShipped),
        typeof(MarkOrderPacked),
        typeof(AmendOrder),
        typeof(FlagOrderForReview)
    ];

    public override Type[] JudgedPayloads => [typeof(LineQuantity), typeof(AddedLine)];   // AmendOrder reaches both

    public override Type[] EventPayloads =>
    [
        typeof(PlacedLine),         // OrderPlaced — exempt, only an event reaches it
        typeof(ConfirmedLine),      // OrderConfirmed — the same
        typeof(PackedLine),         // OrderPacked — the same
        typeof(AmendedLine),        // OrderAmended — the same
        typeof(ProposedLine)        // OrderAmendmentProposed — the same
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
        (typeof(AmendOrder), "OrderId"),
        (typeof(AmendOrder), "AmendmentId"),
        (typeof(AmendOrder), "Lines"),
        (typeof(AmendOrder), "Added"),
        (typeof(AddedLine), "ProductId"),
        (typeof(AddedLine), "Quantity"),
        (typeof(AddedLine), "ReplacesLineId"),
        (typeof(LineQuantity), "LineId"),
        (typeof(LineQuantity), "Quantity"),
        (typeof(FlagOrderForReview), "OrderId"),
        (typeof(FlagOrderForReview), "Reason")
    ];
}
