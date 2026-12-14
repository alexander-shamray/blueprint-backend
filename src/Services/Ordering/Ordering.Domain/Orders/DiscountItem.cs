using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>An amount the order costs less: off one product's line, off one charge, or, naming neither, off the lines
/// together (ADR-339).</summary>
/// <param name="Code">What it was, an <see cref="OpenCode"/>.</param>
/// <param name="Amount">Positive, since money here is never negative (§5.3).</param>
public sealed record DiscountItem(
    string Code,
    Money Amount,
    ProductId? Product = null,
    ChargeKind? Charge = null);

/// <summary>What one line or charge was given, in the order's currency and off what was ordered (ADR-339).</summary>
public sealed record GrantedDiscount(string Code, decimal Amount);
