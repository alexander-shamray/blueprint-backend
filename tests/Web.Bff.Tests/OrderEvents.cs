using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using V2 = Common.Contracts.Ordering.V2;

namespace Web.Bff.Tests;

/// <summary>ADR-051's ten events, each with a fresh message id, as their publishers write them.</summary>
internal static class OrderEvents
{
    public const decimal Total = 59.97m;

    public const string Currency = "GBP";

    public const string TrackingNumber = "SIM-4F2A9C";

    public static readonly Guid Lamp = Guid.Parse("0192f1b0-0000-7000-8000-00000000a1a1");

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
            TotalAmount = Total,
            Currency = Currency,
            Lines = [new PlacedLine(Lamp, 3, 19.99m)],
            ErasedUnder = erasedUnder
        };

    /// <summary>Version 2 of the same placement (ADR-282), its quantity the caller's.</summary>
    public static V2.OrderPlaced PlacedV2(Guid order, Guid customer, DateTimeOffset at, decimal quantity = 3.000m) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = Total,
            AuthorisationAmount = Total,
            Currency = Currency,
            Lines = [new V2.PlacedLine(Guid.CreateVersion7(), Lamp, "C62", quantity, 19.99m)],
            ErasedUnder = []
        };

    public static V2.OrderConfirmed ConfirmedV2(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        decimal quantity = 3.000m) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = Total,
            Currency = Currency,
            Lines = [new V2.ConfirmedLine(Guid.CreateVersion7(), Lamp, "C62", quantity, 19.99m)],
            ErasedUnder = []
        };

    public static OrderConfirmed Confirmed(
        Guid order,
        Guid customer,
        DateTimeOffset at,
        IReadOnlyList<ConfirmedLine>? lines = null,
        IReadOnlyList<Guid>? erasedUnder = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = at,
            OrderId = order,
            CustomerId = customer,
            TotalAmount = Total,
            Currency = Currency,
            Lines = lines ?? [new ConfirmedLine(Lamp, 3, 19.99m)],
            ErasedUnder = erasedUnder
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
