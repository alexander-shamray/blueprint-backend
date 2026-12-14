using System.Linq.Expressions;
using Common.Domain;
using FluentValidation;

namespace Catalog.Application.Products;

/// <summary>What a tax category may be, shared by both commands that name one (§6.3, §10.5).</summary>
internal static class TaxCategoryRules
{
    public static void TaxCategory<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> category) =>
        validator
            .RuleFor(category)
            .Must(value => value is null || OpenCode.Is(value))
            .WithMessage(
                $"'{{PropertyName}}' must be 1 to {OpenCode.MaxLength} lower-case ASCII letters, digits and hyphens.");
}
