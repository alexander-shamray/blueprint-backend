using Common.Contracts.Ordering.V1;

namespace Notifications.Application.Rendering;

/// <summary>The template key of each §3.2 subscription that owes a notice, with the names each may use.</summary>
public static class TemplateKeys
{
    public const string OrderPlaced = "order-placed";

    public const string OrderConfirmed = "order-confirmed";

    /// <summary>An amendment waits for the customer to accept or decline it (ADR-336).</summary>
    public const string OrderAmendmentProposed = "order-amendment-proposed";

    /// <summary>A new price waits for the customer to agree to it, until a time it names (ADR-418).</summary>
    public const string OrderPriceProposed = "order-price-proposed";

    /// <summary>A lower price was applied to an unpaid order, which asks for no answer (ADR-418).</summary>
    public const string OrderPriceLowered = "order-price-lowered";

    /// <summary>An amended order's final total, owed only above revision zero (ADR-327).</summary>
    public const string OrderPacked = "order-packed";

    public const string OrderCancelled = "order-cancelled";

    public const string PaymentDeclined = "payment-declined";

    public const string PaymentRefunded = "payment-refunded";

    public const string ShipmentDispatched = "shipment-dispatched";

    public const string ShipmentDelivered = "shipment-delivered";

    /// <summary>A fiscal receipt the order owed was issued, the sale's or a refund's (ADR-366).</summary>
    public const string ReceiptIssued = "receipt-issued";

    /// <summary>Something the customer buys regularly is running out; it names nothing (ADR-364).</summary>
    public const string RunningOut = "running-out";

    /// <summary>What each key's template may name; a name outside its key's set refuses the host at start.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Placeholders { get; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [OrderPlaced] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency),
            [OrderConfirmed] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency),
            [OrderAmendmentProposed] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency),
            [OrderPriceProposed] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.PreviousAmount,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency,
                PlaceholderNames.AnswerBy),
            [OrderPriceLowered] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.PreviousAmount,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency),
            [OrderPacked] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency),
            [OrderCancelled] = Set(PlaceholderNames.OrderId, PlaceholderNames.Date, PlaceholderNames.CancelReason),
            [PaymentDeclined] = Set(PlaceholderNames.OrderId, PlaceholderNames.Date),
            [PaymentRefunded] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.Amount,
                PlaceholderNames.Currency),
            [ShipmentDispatched] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.TrackingNumber),
            [ShipmentDelivered] = Set(
                PlaceholderNames.OrderId,
                PlaceholderNames.Date,
                PlaceholderNames.TrackingNumber),
            [ReceiptIssued] = Set(PlaceholderNames.OrderId, PlaceholderNames.Date),
            [RunningOut] = Set(),
        };

    /// <summary>Whether a key's notice is about an order, so that one is named to the customer's device.</summary>
    public static bool NamesOrder(string key) => Placeholders[key].Contains(PlaceholderNames.OrderId);

    /// <summary>What each key's push or SMS template may name: its order's reference, nothing else personal.</summary>
    /// <remarks>
    /// A subset of <see cref="Placeholders"/>: both are shown on a lock screen to whoever holds the device, and every
    /// carrier sees the whole content, so neither carries an amount or a tracking number (ADR-270).
    /// </remarks>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> LockScreenPlaceholders { get; } =
        Placeholders.Keys.ToDictionary(
            key => key,
            IReadOnlySet<string> (key) => NamesOrder(key) ? Set(PlaceholderNames.OrderId) : Set(),
            StringComparer.Ordinal);

    /// <summary>The codes a cancellation's map phrases: all of <see cref="CancelReasons"/>', Ordering's.</summary>
    public static IReadOnlyList<string> CancellationCodes { get; } =
    [
        CancelReasons.OutOfStock,
        CancelReasons.StockTimeout,
        CancelReasons.PaymentDeclined,
        CancelReasons.PaymentTimeout,
        CancelReasons.CustomerRequest,
        CancelReasons.PriceDeclined,
        CancelReasons.PriceUnanswered,
    ];

    private static HashSet<string> Set(params string[] names) => new(names, StringComparer.Ordinal);
}
