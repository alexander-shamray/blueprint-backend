using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;

namespace Notifications.Worker.Tests;

/// <summary>§3.2's events for one order or reminder, each under a fresh message id, as its publisher has it.</summary>
internal static class OrderEvents
{
    public static OrderPlaced Placed(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        IReadOnlyList<Guid>? erasedUnder = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = 12345.60m,
            AuthorisationAmount = 12345.60m,
            Currency = "KZT",
            Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 12345.60m)],
            ErasedUnder = erasedUnder ?? []
        };

    public static OrderConfirmed Confirmed(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        IReadOnlyList<Guid>? erasedUnder = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = 12345.60m,
            Currency = "KZT",
            Lines = [new ConfirmedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 12345.60m)],
            ErasedUnder = erasedUnder ?? []
        };

    public static OrderAmendmentProposed Proposed(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        ProposalId = Guid.CreateVersion7(),
        TotalAmount = 12100.50m,
        HeldAmount = 13000m,
        Currency = "KZT",
        ExpiresAt = at.AddMinutes(5),
        Lines = [new ProposedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "KGM", 0m, 1.1m, 11000.45m, null)]
    };

    public static OrderPriceProposed PriceProposed(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        ProposalId = Guid.CreateVersion7(),
        Attempt = 2,
        HeldTotalAmount = 12345.60m,
        TotalAmount = 13000.10m,
        HeldAuthorisationAmount = 12345.60m,
        AuthorisationAmount = 13000.10m,
        Currency = "KZT",
        ExpiresAt = at.AddMinutes(30),
        Lines = []
    };

    /// <summary>Priced lower with nobody asked, so it owes a notice (ADR-417).</summary>
    public static OrderRepriced Repriced(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        Attempt = 2,
        TotalAmount = 11000.10m,
        AuthorisationAmount = 11000.10m,
        SubtotalAmount = 11000.10m,
        DiscountAmount = 0m,
        ChargesAmount = 0m,
        TaxAmount = 0m,
        Currency = "KZT",
        PriceHeldUntil = at.AddHours(1),
        Lines = [],
        PreviousTotalAmount = 12345.60m
    };

    /// <summary>Ordering's reminder, which is about no order (ADR-364).</summary>
    public static RegularPurchasesRunningOut RunningOut(
        Guid reminder,
        Guid customer,
        DateTimeOffset at,
        IReadOnlyList<Guid>? erasedUnder = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = reminder,
            OccurredAt = at,
            ReminderId = reminder,
            CustomerId = customer,
            ErasedUnder = erasedUnder ?? []
        };

    /// <summary>Packed at the first amendment's revision, so it owes the final total (ADR-327).</summary>
    public static OrderPacked Packed(Guid order, DateTimeOffset at, int revision = 1) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        Revision = revision,
        TotalAmount = 11950.40m,
        Currency = "KZT",
        Lines = [new PackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "KGM", 1.2m, 1.1m, 10864m)],
        ErasedUnder = []
    };

    public static OrderCancelled Cancelled(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        string reason,
        string? origin,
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

    public static PaymentDeclined Declined(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        Reason = "do_not_honour_51"
    };

    public static PaymentRefunded Refunded(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        Reference = "pay_ref_zz",
        Amount = 12345.60m,
        Currency = "KZT"
    };

    public static ShipmentDispatched Dispatched(Guid order, DateTimeOffset at, string trackingNumber = "ZZ-0042") =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            TrackingNumber = trackingNumber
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

    public static ShipmentDelivered Delivered(Guid order, DateTimeOffset at) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = at,
        OrderId = order,
        TrackingNumber = "ZZ-0042"
    };
}
