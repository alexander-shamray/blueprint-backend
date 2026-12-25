using Ordering.Application.Orders.QuoteOrder;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.GetCart;

/// <summary>Everything a client shows of a cart, which every change answers with (ADR-349).</summary>
/// <param name="Version">What <c>PlaceOrder</c> takes back; zero where there is no cart.</param>
/// <param name="Quote">What the available lines would cost as an order; null where no line is available.</param>
/// <param name="Problem">Why <paramref name="Quote"/> is less than the whole price of the available lines.</param>
/// <param name="IsCopy">True for a copy of a shared cart, which may be returned to its sender (ADR-355).</param>
public sealed record CartView(
    long Version,
    string? Currency,
    IReadOnlyList<CartLineView> Lines,
    IReadOnlyList<string> Codes,
    CartDestination? Destination,
    OrderQuote? Quote,
    CartProblem? Problem,
    bool IsCopy = false)
{
    internal static CartView None { get; } = new(0, null, [], [], null, null, null);
}

/// <param name="Availability">A <see cref="CartLineAvailability"/> code; an order takes only <c>available</c>.</param>
/// <param name="ProductName">Null where no event that names it has reached Ordering, or it is unavailable.</param>
/// <param name="Unit">This and the two after it are null for a product that is unavailable.</param>
public sealed record CartLineView(
    Guid ProductId,
    decimal Quantity,
    string Availability,
    string? ProductName,
    string? Unit,
    decimal? QuantityStep,
    decimal? UnitPrice);

/// <summary>An order's own refusal, in its code and its words (§10.5).</summary>
/// <param name="RefusedCode">The code of the cart's that was refused; null where the refusal is of none.</param>
/// <param name="Reason">The pricing service's reason for it; null where it is not known or there is none.</param>
public sealed record CartProblem(string Code, string Detail, string? RefusedCode, string? Reason);

/// <summary>Whether a line could be ordered as it stands, on what Ordering knows, which is not the stock (ADR-349).
/// </summary>
public static class CartLineAvailability
{
    public const string Available = "available";

    /// <summary>Withdrawn, suspended, or never priced in the cart's currency.</summary>
    public const string Unavailable = "unavailable";

    public const string QuantityOffStep = "quantity_off_step";

    public const string QuantityBelowMinorUnit = "quantity_below_minor_unit";
}
