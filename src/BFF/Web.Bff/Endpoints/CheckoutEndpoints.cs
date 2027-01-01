// Removed with: Catalog
using System.Globalization;
using Catalog.Pricing.V1;
using Common.Domain;
using Common.Web;
using FluentValidation;

namespace Web.Bff.Endpoints;

/// <summary>The checkout screen, and the only thing in this host that spends §9.7's hop budget.</summary>
public static class CheckoutEndpoints
{
    /// <summary>The 422's code: a line's quantity is not a multiple of its product's step (ADR-311).</summary>
    public const string QuantityOffStepCode = "quote.quantity_off_step";

    /// <summary>The 422's code: a priced line's amount rounds to nothing, which the order refuses (ADR-311).</summary>
    public const string QuantityBelowMinorUnitCode = "quote.quantity_below_minor_unit";

    public static void MapCheckoutEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/checkout")
            .WithTags("Checkout")
            // Fail closed at the group (§11.4); §11.2 has every host validate, whatever the gateway checked.
            .RequireAuthorization();

        group
            // POST, and v1 changed in place rather than growing a v2 (ADR-045).
            .MapPost(
                "/quote",
                async (
                    QuoteRequest request,
                    IValidator<QuoteRequest> validator,
                    Pricing.PricingClient pricing,
                    CancellationToken ct) =>
                {
                    // Before the hop, so a request that cannot succeed spends none of §9.7's budget.
                    await validator.ValidateAndThrowAsync(request, ct);

                    // Merged by product, as the order merges the same basket (ADR-045); the reply shows the sum.
                    Dictionary<Guid, decimal> quantities = [];
                    foreach (QuoteRequestLine line in request.Lines)
                        quantities[line.ProductId] = quantities.GetValueOrDefault(line.ProductId) + line.Quantity;

                    Guid[] requested = [.. quantities.Keys];

                    GetPricesRequest pricesRequest = new() { Currency = request.Currency };
                    pricesRequest.ProductId.AddRange(requested.Select(id => id.ToString()));

                    // No product-count ceiling here: Catalog's GetPricesValidator owns that number (§4.3).
                    GetPricesReply reply = await pricing.GetPricesAsync(pricesRequest, cancellationToken: ct);

                    List<QuoteLine> lines = new(reply.Price.Count);
                    List<OffStepLine> offStep = [];
                    List<Guid> costless = [];
                    decimal authorisationAmount = 0m;

                    // The reply is checked against the question rather than trusted to have answered it (§9.7).
                    HashSet<Guid> outstanding = [.. requested];

                    foreach (ProductPrice price in reply.Price)
                    {
                        // Invariant culture and no AllowThousands: a wire format has no group separators.
                        if (!decimal.TryParse(
                                price.Amount,
                                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                                CultureInfo.InvariantCulture,
                                out decimal amount))
                        {
                            throw new InvalidOperationException(
                                $"Catalog returned '{price.Amount}' as the price of product " +
                                $"{price.ProductId}, which is not a decimal in the invariant form " +
                                "pricing.proto specifies.");
                        }

                        // Parsed, then refused (§9.7): refusing the sign in the parse would call "-1.00" no decimal.
                        if (amount < 0)
                        {
                            throw new InvalidOperationException(
                                $"Catalog priced product {price.ProductId} at '{price.Amount}', which is " +
                                "negative. pricing.proto states the amount is never negative and Catalog's " +
                                "own Money refuses one, so this is a contract violation rather than a " +
                                "price.");
                        }

                        if (!string.Equals(price.Currency, request.Currency, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                $"Catalog priced product {price.ProductId} in '{price.Currency}' for a " +
                                $"'{request.Currency}' request. A reply's currency is the amount's own " +
                                "label (pricing.proto), so the two disagreeing is a contract violation " +
                                "rather than a quote.");
                        }

                        Guid pricedProduct = Guid.Parse(price.ProductId);

                        if (!outstanding.Remove(pricedProduct))
                        {
                            throw new InvalidOperationException(
                                $"Catalog priced product {pricedProduct}, which this request either did " +
                                "not ask about or has already been answered. pricing.proto promises one " +
                                "price per product, and a quote that totalled the extra would be wrong " +
                                "in a way only the arithmetic shows.");
                        }

                        // Absent is a Catalog older than the fields, whose every product is a piece (pricing.proto).
                        string unit = price.HasUnit ? price.Unit : UnitsOfMeasure.Piece;
                        decimal step = price.HasQuantityStep ? StepOf(price) : 1m;
                        decimal tolerance = price.HasQuantityTolerance ? ToleranceOf(price) : 0m;

                        // Each requested line, as PlaceOrder judges them, so the quote refuses what the order will.
                        if (request.Lines.Any(line => line.ProductId == pricedProduct && line.Quantity % step != 0))
                            offStep.Add(new OffStepLine(pricedProduct, unit, step));

                        // Keyed by the id the reply named, never by position: Catalog may answer in any order.
                        decimal quantity = quantities[pricedProduct];
                        decimal lineTotal = LineAmount.Of(amount, quantity, request.Currency);

                        // The merged quantity's bound, as PlaceOrder fixes it, so "up to" is the order's (ADR-316).
                        authorisationAmount += LineAmount.Of(
                            amount,
                            UnitsOfMeasure.UpperBound(quantity, tolerance, unit),
                            request.Currency);

                        if (amount > 0 && lineTotal == 0)
                            costless.Add(pricedProduct);

                        lines.Add(
                            new QuoteLine(
                                pricedProduct,
                                price.Name,
                                amount,
                                quantity,
                                lineTotal,
                                unit,
                                step));
                    }

                    // 422, not 400: the request was well-formed, and only Catalog's reply holds the step.
                    if (offStep.Count > 0)
                    {
                        return Results.Problem(
                            detail: "A quantity is not a multiple of its product's step. Send each product's " +
                                    "quantity in the steps this reply names.",
                            statusCode: StatusCodes.Status422UnprocessableEntity,
                            extensions: new Dictionary<string, object?>
                            {
                                ["code"] = QuantityOffStepCode,
                                ["offStep"] = offStep
                            });
                    }

                    if (costless.Count > 0)
                    {
                        return Results.Problem(
                            detail: "A quantity is too small to cost anything at its product's price.",
                            statusCode: StatusCodes.Status422UnprocessableEntity,
                            extensions: new Dictionary<string, object?>
                            {
                                ["code"] = QuantityBelowMinorUnitCode,
                                ["products"] = costless
                            });
                    }

                    HashSet<Guid> priced = [.. lines.Select(line => line.ProductId)];

                    // Upper case, as Catalog and Ordering return it, so a client comparing an order's currency
                    // with the quote's sees one code; the validator admits three ASCII letters in either case.
                    return Results.Ok(
                        new QuoteResponse(
                            request.Currency.ToUpperInvariant(),
                            lines,
                            lines.Sum(line => line.LineTotal),
                            authorisationAmount,
                            [.. requested.Where(id => !priced.Contains(id))]));
                })
            // Prices a basket and writes nothing (§9.7).
            .RetrySafe(RetrySafety.ReadOnly)
            .WithName("Quote");
    }

    /// <summary>The step as pricing.proto writes it; one that is no positive decimal is a contract violation.</summary>
    private static decimal StepOf(ProductPrice price)
    {
        if (!decimal.TryParse(
                price.QuantityStep,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal step)
            || step <= 0)
        {
            throw new InvalidOperationException(
                $"Catalog answered '{price.QuantityStep}' as the quantity step of product {price.ProductId}, " +
                "which is not the positive decimal pricing.proto specifies.");
        }

        return step;
    }

    /// <summary>The tolerance as pricing.proto writes it; one outside zero to one is a contract violation.</summary>
    private static decimal ToleranceOf(ProductPrice price)
    {
        if (!decimal.TryParse(
                price.QuantityTolerance,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal tolerance)
            || tolerance > 1)
        {
            throw new InvalidOperationException(
                $"Catalog answered '{price.QuantityTolerance}' as the quantity tolerance of product " +
                $"{price.ProductId}, which is not the fraction from zero to one pricing.proto specifies.");
        }

        return tolerance;
    }

    /// <summary>A product the request asked for in a quantity off its step, and the step it is sold in.</summary>
    private sealed record OffStepLine(Guid ProductId, string Unit, decimal QuantityStep);
}
