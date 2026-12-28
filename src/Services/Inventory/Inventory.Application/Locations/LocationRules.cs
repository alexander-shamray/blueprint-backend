using System.Linq.Expressions;
using Common.Application;
using FluentValidation;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations;

/// <summary>What a location's members may hold, shared by every command that sets one (§6.3, §10.5).</summary>
internal static class LocationRules
{
    // No space at an end: another system finds the location by its code and may compare it exactly, where SQL
    // Server's comparison takes 'A' and 'A ' as one code (ADR-317). A dot segment names no route there (ADR-212).
    public static void Code<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> code) =>
        validator
            .RuleFor(code)
            .NotEmpty()
            .MaximumLength(Location.MaxCodeLength)
            .Must(value => value is null || (ThirdPartyText.Recordable(value, int.MaxValue) &&
                value.Trim().Length == value.Length &&
                (value.Length == 0 || PathSegment.Holds(value))))
            .WithMessage("'{PropertyName}' must be visible characters with no space at either end, not '.' or '..'.");

    public static void Name<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> name) =>
        validator
            .RuleFor(name)
            .NotEmpty()
            .MaximumLength(Location.MaxNameLength)
            .Must(value => string.IsNullOrWhiteSpace(value) || ThirdPartyText.Recordable(value, int.MaxValue))
            .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.");

    public static void Rank<T>(AbstractValidator<T> validator, Expression<Func<T, int?>> rank) =>
        validator.RuleFor(rank).NotNull().GreaterThanOrEqualTo(0);
}
