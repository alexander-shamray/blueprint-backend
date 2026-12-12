using FluentValidation;

namespace Ordering.Application.Orders.Packing.FindPackingProducts;

/// <summary>The search's bound, which bounds the patterns one statement matches each name against (§10.5).</summary>
public sealed class FindPackingProductsValidator : AbstractValidator<FindPackingProductsQuery>
{
    /// <summary>A product name's own ceiling: no name holds more.</summary>
    public const int MaxQueryLength = 200;

    public FindPackingProductsValidator()
    {
        RuleFor(x => x.Query).MaximumLength(MaxQueryLength);
    }
}
