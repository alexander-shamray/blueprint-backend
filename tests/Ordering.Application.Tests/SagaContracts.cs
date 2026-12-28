using Common.Contracts.Inventory.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;

namespace Ordering.Application.Tests;

/// <summary>The events §9.6's saga reacts to, built for a test.</summary>
/// <remarks>
/// A builder, because every member §12.6 does not list as additive is <c>required</c>; <c>OccurredAt</c> is
/// fixed because the saga copies it onto <c>StartedAt</c>.
/// </remarks>
internal static class SagaContracts
{
    internal static readonly DateTimeOffset Occurred = new(2026, 8, 19, 9, 0, 0, TimeSpan.Zero);

    internal static readonly Guid Product = Guid.Parse("6f0b1f7e-0d4f-4c53-9a2f-0b6a1e2d3c40");

    internal const decimal Total = 129.98m;

    internal const decimal RepricedTotal = 139.98m;

    internal const decimal RepricedAuthorisation = 141.2375m;

    internal const string Currency = "EUR";

    /// <summary>At a quantity no integer could carry, so a line the saga maps keeps its fraction (ADR-282).</summary>
    internal static OrderPlaced OrderPlaced(Guid orderId, Guid customerId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        CustomerId = customerId,
        TotalAmount = Total,
        AuthorisationAmount = Total,
        Currency = Currency,
        Lines = [new PlacedLine(Guid.CreateVersion7(), Product, "KGM", 1.25m, 103.98m)],
        ErasedUnder = []
    };

    internal static StockReserved StockReserved(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId
    };

    internal static StockReservationFailed StockReservationFailed(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        UnavailableProductIds = [Product]
    };

    internal static PaymentAuthorised PaymentAuthorised(Guid orderId, string reference) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        Reference = reference,
        Amount = Total,
        Currency = Currency
    };

    internal static PaymentDeclined PaymentDeclined(Guid orderId, string reason) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        Reason = reason
    };

    internal static StockReleased StockReleased(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId
    };

    /// <summary>A cancellation from §11.4's endpoint or the saga's own echo, either carrying any reason.</summary>
    /// <remarks>
    /// <c>origin</c> defaults to <see cref="CancelOrigins.User"/>, so a test that states none meets the
    /// missing-instance branch's fault rather than its silent return.
    /// </remarks>
    internal static OrderCancelled OrderCancelled(
        Guid orderId,
        Guid customerId,
        string reason,
        string? origin = CancelOrigins.User) => new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = Occurred,
            OrderId = orderId,
            CustomerId = customerId,
            Reason = reason,
            Origin = origin
        };

    /// <summary>The aggregate's own confirmation, which §9.6's <c>AwaitingConfirmation</c> waits for.</summary>
    /// <remarks>No delivery address: a broadcast event carries identifiers, not personal data (ADR-035).</remarks>
    internal static OrderConfirmed OrderConfirmed(Guid orderId, Guid customerId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        CustomerId = customerId,
        TotalAmount = Total,
        Currency = Currency,
        Lines = [new ConfirmedLine(Guid.CreateVersion7(), Product, "KGM", 1.25m, 103.98m)],
        ErasedUnder = []
    };

    internal static OrderPriceHoldExtended OrderPriceHoldExtended(
        Guid orderId,
        DateTimeOffset heldUntil,
        int attempt = 1) => new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = Occurred,
            OrderId = orderId,
            Attempt = attempt,
            PriceHeldUntil = heldUntil
        };

    internal static OrderPricesMoved OrderPricesMoved(Guid orderId, int attempt = 1) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        Attempt = attempt
    };

    internal static PaymentAttemptEnded PaymentAttemptEnded(Guid orderId, int attempt = 1) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        Attempt = attempt
    };

    internal static OrderPriceProposed OrderPriceProposed(
        Guid orderId,
        DateTimeOffset expiresAt,
        int attempt = 2) => new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = Occurred,
            OrderId = orderId,
            ProposalId = Guid.CreateVersion7(),
            Attempt = attempt,
            HeldTotalAmount = Total,
            TotalAmount = Total + 10m,
            HeldAuthorisationAmount = Total,
            AuthorisationAmount = Total + 10m,
            Currency = Currency,
            ExpiresAt = expiresAt,
            Lines = [new ProposedPrice(Guid.CreateVersion7(), Product, 83.184m, 91.184m)]
        };

    /// <summary>An authorisation amount finer than a cent, which the saga must hand on as it came.</summary>
    internal static OrderRepriced OrderRepriced(
        Guid orderId,
        DateTimeOffset heldUntil,
        int attempt = 2) => new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = Occurred,
            OrderId = orderId,
            Attempt = attempt,
            TotalAmount = RepricedTotal,
            AuthorisationAmount = RepricedAuthorisation,
            SubtotalAmount = RepricedTotal,
            DiscountAmount = 0m,
            ChargesAmount = 0m,
            TaxAmount = 0m,
            Currency = Currency,
            PriceHeldUntil = heldUntil,
            Lines = [new RepricedLine(Guid.CreateVersion7(), Product, 91.184m, 0m, 0m)]
        };

    internal static ShipmentDispatched ShipmentDispatched(Guid orderId, string tracking) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = Occurred,
        OrderId = orderId,
        TrackingNumber = tracking
    };
}
