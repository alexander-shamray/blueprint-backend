using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>An amount the order costs beside its lines, priced and taxed by the caller (ADR-339).</summary>
/// <param name="Tax">Null for <see cref="TaxRate.None"/>.</param>
public sealed record ChargeItem(ChargeKind Kind, Money Amount, TaxRate? Tax = null);
