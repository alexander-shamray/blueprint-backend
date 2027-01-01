// Removed with: Catalog
using Common.Application;
using Common.Contracts.Ordering.V1;
using FluentValidation;

namespace Web.Bff.Endpoints;

/// <summary>A basket as the screen holds it; a repeated product's quantities are merged, as the order does.</summary>
/// <remarks>A POST body of records rather than a query string or two parallel arrays (ADR-045).</remarks>
public sealed record QuoteRequest(string Currency, IReadOnlyList<QuoteRequestLine> Lines);

/// <summary>A quantity in the product's unit; the endpoint judges the step, which only Catalog's reply holds.</summary>
public sealed record QuoteRequestLine(Guid ProductId, decimal Quantity);

/// <summary>§6.4's validator, which <c>CheckoutEndpoints</c> calls itself because this host has no pipeline.</summary>
/// <remarks>The bounds are <see cref="OrderLimits"/>'s, so a quote refuses what the order will (§4.3).</remarks>
internal sealed class QuoteRequestValidator : AbstractValidator<QuoteRequest>
{
    public QuoteRequestValidator()
    {
        // NotEmpty first, because Matches skips null; \z, because .NET's $ matches before a trailing newline.
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");

        RuleFor(x => x.Lines).NotEmpty();
        this.RuleForList(
            x => x.Lines,
            OrderLimits.MaxLines,
            $"A quote cannot contain more than {OrderLimits.MaxLines} lines.",
            each: lines => lines.ChildRules(line =>
            {
                line.RuleFor(l => l.ProductId).NotEmpty();
                // Above zero, not one: the smallest quantity is the product's step (ADR-311).
                line
                    .RuleFor(l => l.Quantity)
                    .GreaterThan(0m)
                    .LessThanOrEqualTo(OrderLimits.MaxQuantity);
            }),
            // Cascade(Stop), as a JSON [null] binds as a null element, which the second rule would dereference.
            whole: () => RuleFor(x => x.Lines)
                .Cascade(CascadeMode.Stop)
                .Must(lines => lines.All(line => line is not null))
                .WithMessage("A quote line cannot be null.")
                // Over the merged quantity, as the order merges a repeated product (ADR-045); each line clamped
                // first, because a decimal Sum past its range throws a 500 before the per-line rules run.
                .Must(lines => lines
                    .GroupBy(line => line.ProductId)
                    .All(product => product.Sum(line => Math.Clamp(line.Quantity, 0m, OrderLimits.MaxQuantity + 1))
                        <= OrderLimits.MaxQuantity))
                .WithMessage($"A quote cannot contain more than {OrderLimits.MaxQuantity} of one product."));
    }
}
