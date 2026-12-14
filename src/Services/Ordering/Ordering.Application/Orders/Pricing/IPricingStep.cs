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

/// <param name="Subtotal">The goods as ordered, before any charge and any tax added to them.</param>
public sealed record PricingRequest(Money Subtotal, IReadOnlyList<string> Codes);

/// <param name="Charges">One of a kind at most (ADR-339).</param>
public sealed record PricingAnswer(IReadOnlyList<PricedCharge> Charges);

/// <param name="TaxCategory">Ordering's table gives it a rate, the default's where this is null.</param>
public sealed record PricedCharge(ChargeKind Kind, Money Amount, string? TaxCategory);
