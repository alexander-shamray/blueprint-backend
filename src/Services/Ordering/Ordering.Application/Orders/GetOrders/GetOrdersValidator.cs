using FluentValidation;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.GetOrders;

/// <summary>The list's closed set of statuses, as §10.5's field-keyed 400.</summary>
public sealed class GetOrdersValidator : AbstractValidator<GetOrdersQuery>
{
    private static readonly HashSet<string> Statuses = new(Enum.GetNames<OrderStatus>(), StringComparer.Ordinal);

    public GetOrdersValidator()
    {
        // By name, as the column holds it (§7.2); an enum parameter would take a number as well.
        RuleFor(x => x.Status)
            .Must(status => string.IsNullOrEmpty(status) || Statuses.Contains(status))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", Statuses)}.");
    }
}
