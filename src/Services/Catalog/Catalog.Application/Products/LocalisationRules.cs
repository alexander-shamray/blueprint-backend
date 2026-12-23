using System.Linq.Expressions;
using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using Common.Application;
using FluentValidation;

namespace Catalog.Application.Products;

/// <summary>What ADR-284's description and localisations may hold, and a read's locale (§6.3, §10.5).</summary>
internal static class LocalisationRules
{
    // The subset of RFC 5646 a shop names a language by: no variant, extension or private use, so one locale has one
    // spelling. \z rather than $, which matches before a trailing line feed.
    private const string LocaleTag = @"^[a-z]{2,3}(-[A-Z][a-z]{3})?(-([A-Z]{2}|[0-9]{3}))?\z";

    internal const string NotText =
        "'{PropertyName}' must not be blank, nor contain control, format or broken characters but a line feed.";

    public static void Description<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> description) =>
        validator
            .RuleFor(description)
            .MaximumLength(Product.MaxDescriptionLength)
            .Must(BeText)
            .WithMessage(NotText);

    /// <summary>Bounded and no more, since a tag nothing is stored under reads the fallback (ADR-377).</summary>
    public static void AskedLocale<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> locale) =>
        validator.RuleFor(locale).MaximumLength(ProductLocalisation.MaxLocaleLength);

    /// <summary>A tag's language subtag, so <c>de-AT</c> reads a name stored under <c>de</c>; null for none.</summary>
    public static string? LanguageOf(string? locale) =>
        locale?.Split('-', 2)[0] is { Length: > 0 } language ? language : null;

    public static void Localisations<T>(
        AbstractValidator<T> validator,
        Expression<Func<T, IEnumerable<LocalisationInput>?>> localisations) =>
        Localisations(
            validator,
            localisations,
            l => l.Locale,
            l => l.Name,
            Product.MaxLocalisations,
            PublishProductValidator.MaxNameLength,
            localisation => Description(localisation, l => l.Description));

    public static void Localisations<T, TInput>(
        AbstractValidator<T> validator,
        Expression<Func<T, IEnumerable<TInput>?>> localisations,
        Expression<Func<TInput, string>> locale,
        Expression<Func<TInput, string>> name,
        int maxLocalisations,
        int maxNameLength,
        Action<InlineValidator<TInput>>? others = null)
        where TInput : class
    {
        Func<TInput, string> localeOf = locale.Compile();

        validator
            .RuleFor(localisations)
            .Must(values => values is null || values.Count() <= maxLocalisations)
            .WithMessage($"'{{PropertyName}}' must hold at most {maxLocalisations} localisations.")
            .Must(values => HaveDistinctLocales(values, localeOf))
            .WithMessage("'{PropertyName}' must name each locale once.");

        validator
            .RuleForEach(localisations)
            .NotNull()
            .ChildRules(localisation =>
            {
                localisation
                    .RuleFor(locale)
                    .NotEmpty()
                    .Matches(LocaleTag)
                    .WithMessage(
                        "'{PropertyName}' must be a language, then optionally a script and a region, each in its " +
                        "registry's case, such as de, de-AT or sr-Latn-RS.");
                localisation
                    .RuleFor(name)
                    .NotEmpty()
                    .MaximumLength(maxNameLength)
                    .Must(PublishProductValidator.BeVisibleText)
                    .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.");
                others?.Invoke(localisation);
            });
    }

    // A missing element or locale is the element rules' failure, so it is left out here.
    private static bool HaveDistinctLocales<TInput>(IEnumerable<TInput>? values, Func<TInput, string> localeOf)
        where TInput : class
    {
        List<string> locales = values?.OfType<TInput>().Select(localeOf).OfType<string>().ToList() ?? [];
        return locales.Distinct(StringComparer.OrdinalIgnoreCase).Count() == locales.Count;
    }

    // A description is paragraphs, as a composition is, so a line feed is the one control character either keeps.
    internal static bool BeText(string? text) =>
        text is null || ThirdPartyText.Recordable(text.Replace('\n', ' '), int.MaxValue);
}
