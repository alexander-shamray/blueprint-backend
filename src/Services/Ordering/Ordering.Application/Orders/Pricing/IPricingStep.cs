using Common.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Pricing;

/// <summary>What an order is charged beside its goods and the customer's tip, or why a code is refused (ADR-345).
/// </summary>
public interface IPricingStep
{
    /// <summary>Has no effect anywhere, so a quote may ask it as often as a client likes.</summary>
    Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request, CancellationToken ct);
}

/// <param name="Customer">Null for a caller whose subject is no GUID, who may quote and not place (§11.4).</param>
/// <param name="Lines">One a product, as the order keeps them.</param>
/// <param name="Subtotal">The goods as ordered, before any charge and any tax added to them.</param>
/// <param name="Destination">Null for a cart nobody has said the destination of, which a step may refuse.</param>
/// <param name="Codes">What the customer typed in, each once.</param>
public sealed record PricingRequest(
    CustomerId? Customer,
    IReadOnlyList<PricingLine> Lines,
    Money Subtotal,
    PricingDestination? Destination,
    IReadOnlyList<string> Codes);

public sealed record PricingLine(ProductId Product, decimal Quantity, string Unit, Money Amount);

/// <summary>As much of the address as a price turns on: never the street, a detail of the door or a name (ADR-347).
/// </summary>
public sealed record PricingDestination(
    string PostalCode,
    string City,
    string Country,
    decimal? Latitude,
    decimal? Longitude);

/// <param name="Charges">One of a kind at most, and never a tip, which is the customer's own (ADR-339).</param>
/// <param name="Discounts">Each within what is left of the line, the charge or the order it is off.</param>
public sealed record PricingAnswer(IReadOnlyList<PricedCharge> Charges, IReadOnlyList<DiscountItem> Discounts);

/// <param name="TaxCategory">Ordering's table gives it a rate, the default's where this is null.</param>
public sealed record PricedCharge(ChargeKind Kind, Money Amount, string? TaxCategory);
