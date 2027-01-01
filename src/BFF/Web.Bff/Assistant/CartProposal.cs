// Removed with: Catalog
using System.Text.Json.Nodes;
using Catalog.Pricing.V1;
using Common.Assistant.Tools;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Web.Bff.Endpoints;

namespace Web.Bff.Assistant;

/// <summary>Products and quantities the assistant suggests, priced by this host (ADR-351).</summary>
/// <remarks>No cart holds it: once the customer accepts, their client sends each line (E.6.19).</remarks>
/// <param name="Total">The lines alone; what stands beside them is the cart's to say.</param>
public sealed record CartProposal(string Currency, IReadOnlyList<QuoteLine> Lines, decimal Total)
{
    /// <summary>The most products one proposal names, as a client that accepts sends a request for each.</summary>
    public const int MaxLines = 20;

    /// <summary>The whole proposal the model asked for, or a refusal naming the products to ask again about.</summary>
    internal static async Task<ToolOutcome> AnswerAsync(
        Pricing.PricingClient pricing,
        JsonObject input,
        CancellationToken cancellationToken)
    {
        if (!ToolAnswer.TryCurrency(input, out string currency))
            return ToolAnswer.Refused("currency_not_an_iso_code");

        if (input["lines"] is not JsonArray { Count: >= 1 and <= MaxLines } asked)
            return ToolAnswer.Refused("lines_missing_or_too_many");

        Dictionary<Guid, decimal> quantities = [];

        foreach (JsonNode? node in asked)
        {
            if (node is not JsonObject line || !ToolAnswer.TryGuid(line, "product_id", out Guid product))
                return ToolAnswer.Refused("product_id_not_a_uuid");

            if (line["quantity"] is not JsonValue value || !value.TryGetValue(out decimal quantity) ||
                quantity <= 0 || quantity > OrderLimits.MaxQuantity)
            {
                return ToolAnswer.Refused("quantity_out_of_bounds", product);
            }

            // Not summed, as a quote's are: a quantity is what the cart's line becomes, so two contradict.
            if (!quantities.TryAdd(product, quantity))
                return ToolAnswer.Refused("product_named_twice", product);
        }

        GetPricesRequest request = new() { Currency = currency };
        request.ProductId.AddRange(quantities.Keys.Select(id => id.ToString()));

        GetPricesReply reply = await pricing.GetPricesAsync(request, cancellationToken: cancellationToken);

        Dictionary<Guid, PricedProduct> priced = [];

        foreach (ProductPrice price in reply.Price)
        {
            // §9.7's rule 6: a price malformed, unasked for or given twice is Catalog's fault, not a proposal.
            if (PricedProduct.Of(price, currency) is not { } product ||
                !quantities.ContainsKey(product.ProductId) ||
                !priced.TryAdd(product.ProductId, product))
            {
                return ToolAnswer.Refused("catalog_unavailable");
            }
        }

        // Refused whole and never priced in part, so what the customer is shown is all the model said it would be.
        Guid[] missing = [.. quantities.Keys.Where(id => !priced.ContainsKey(id))];

        if (missing.Length > 0)
            return ToolAnswer.Refused("product_not_offered", missing);

        Guid[] offStep = [.. quantities.Where(q => q.Value % priced[q.Key].QuantityStep != 0).Select(q => q.Key)];

        if (offStep.Length > 0)
            return ToolAnswer.Refused("quantity_off_step", offStep);

        QuoteLine[] lines = [.. quantities.Select(q => LineOf(priced[q.Key], q.Value, currency))];
        Guid[] costless = [.. lines.Where(l => l.Amount > 0 && l.LineTotal == 0).Select(l => l.ProductId)];

        return costless.Length > 0
            ? ToolAnswer.Refused("quantity_below_minor_unit", costless)
            : ToolAnswer.Shown(new CartProposal(currency, lines, lines.Sum(l => l.LineTotal)));
    }

    private static QuoteLine LineOf(PricedProduct product, decimal quantity, string currency) =>
        new(
            product.ProductId,
            product.Name,
            product.Price.Amount,
            quantity,
            LineAmount.Of(product.Price.Amount, quantity, currency),
            product.Unit,
            product.QuantityStep);
}
