// Removed with: Catalog
namespace Web.Bff.Endpoints;

/// <summary>What the order form needs to render, in one response (§10.1): the total is computed here because every
/// client would otherwise compute it, and two clients computing a total is two places to get rounding wrong.</summary>
/// <param name="Total">The sum of every <see cref="QuoteLine.LineTotal"/>, quantities and all (ADR-045).</param>
/// <param name="AuthorisationAmount">Each line at its upper bound, so a client can say "up to" (ADR-316).</param>
/// <param name="Unpriced">The products Catalog returned no price for, named rather than silently dropped.</param>
public sealed record QuoteResponse(
    string Currency,
    IReadOnlyList<QuoteLine> Lines,
    decimal Total,
    decimal AuthorisationAmount,
    IReadOnlyList<Guid> Unpriced);

/// <summary>One priced product on the order form, echoing the requested quantity so the reply stands alone.</summary>
/// <param name="LineTotal">Computed here, so the client computes no money.</param>
/// <param name="Unit">The unit <paramref name="Amount"/> is the price of one of, and the quantity's (ADR-268).</param>
/// <param name="QuantityStep">What a quantity of the product is a multiple of, so a client steps it (ADR-311).</param>
public sealed record QuoteLine(
    Guid ProductId,
    string Name,
    decimal Amount,
    decimal Quantity,
    decimal LineTotal,
    string Unit,
    decimal QuantityStep);
