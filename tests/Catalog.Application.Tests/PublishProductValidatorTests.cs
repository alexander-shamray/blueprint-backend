using System.Globalization;
using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using Common.Application;
using FluentValidation.Results;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

public class PublishProductValidatorTests
{
    private static readonly PublishProductValidator Validator = new();

    private static PublishProductCommand Valid() =>
        new(Guid.CreateVersion7(), "Walnut desk", ProductImageKey(), 19.99m, "EUR");

    private static string ProductImageKey() =>
        ProductImageKeys.UploadKey(Guid.CreateVersion7(), Guid.CreateVersion7(), "jpg");

    [Fact]
    public void A_valid_command_passes()
    {
        Validator.Validate(Valid()).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_missing_image_key_is_valid()
    {
        Validator.Validate(Valid() with { ImageKey = null }).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void The_longest_key_is_valid()
    {
        // The positive half of the bound, since a rule refusing every key passes every case in Invalid().
        string longest = ProductImageKeys.ProductKey(Guid.CreateVersion7(), Guid.CreateVersion7(), "webp");

        longest.Length.ShouldBe(ProductImageKeys.LongestDestinationKeyLength);
        Validator.Validate(Valid() with { ImageKey = longest }).IsValid.ShouldBeTrue();
    }

    /// <summary>The positive half of the name rule: a pair is one character, and a script is not a control.</summary>
    [Theory]
    [InlineData("Walnut desk \U0001F333")]
    [InlineData("Schreibtisch aus Nussbaum")]
    [InlineData("\u66F8\u304D\u7269\u673A")]
    [InlineData("\u0645\u0643\u062A\u0628")]
    public void A_name_of_visible_characters_in_any_script_is_valid(string name)
    {
        Validator.Validate(Valid() with { Name = name }).IsValid.ShouldBeTrue(name);
    }

    /// <summary>Each character a buyer would read differently from what the name holds (ADR-085).</summary>
    [Theory]
    [InlineData("Walnut\u202Edesk")]
    [InlineData("Walnut\u2066desk\u2069")]
    [InlineData("Wal\u200Bnut desk")]
    [InlineData("Walnut\u200Ddesk")]
    [InlineData("Walnut\ndesk")]
    [InlineData("Walnut\rdesk")]
    [InlineData("Walnut\u2028desk")]
    [InlineData("Walnut\u2029desk")]
    [InlineData("Walnut\u0000desk")]
    public void A_name_with_an_invisible_or_broken_character_fails(string name)
    {
        ValidationResult result = Validator.Validate(Valid() with { Name = name });

        result.Errors.ShouldContain(f => f.PropertyName == nameof(PublishProductCommand.Name), name);
    }

    /// <summary>Built at run time: xUnit serialises theory data, and a lone surrogate comes back as U+FFFD.</summary>
    [Fact]
    public void A_name_with_half_a_surrogate_pair_fails()
    {
        string[] broken = ["Walnut desk" + '\uD83C', '\uDF33' + "Walnut desk"];

        foreach (string name in broken)
        {
            Validator.Validate(Valid() with { Name = name }).Errors
                .ShouldContain(f => f.PropertyName == nameof(PublishProductCommand.Name));
        }
    }

    [Fact]
    public void A_name_holding_an_unassigned_code_point_fails()
    {
        // What a byte-order mark read the wrong way round becomes (ADR-386).
        string name = "Milk" + '\uFFFE';

        Validator.Validate(Valid() with { Name = name }).Errors
            .ShouldContain(f => f.PropertyName == nameof(PublishProductCommand.Name));
    }

    [Fact]
    public void A_zero_amount_is_valid()
    {
        // Free is a price; Money.Of agrees. The refused half is negative.
        Validator.Validate(Valid() with { Amount = 0m }).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void An_amount_under_storages_bound_once_rounded_to_its_currency_is_valid()
    {
        // A three-place currency keeps a fils that two places would round up past decimal(19,4)'s capacity.
        Validator
            .Validate(Valid() with { Amount = 999_999_999_999_999.999m, Currency = "KWD" })
            .IsValid.ShouldBeTrue();
        Validator
            .Validate(Valid() with { Amount = 999_999_999_999_998.5m, Currency = "JPY" })
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void The_defaults_written_out_are_valid()
    {
        Validator
            .Validate(Valid() with { Unit = "C62", QuantityStep = 1.000m, QuantityTolerance = 0m })
            .IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("0.1")]
    [InlineData("0.1234")]
    [InlineData("1")]
    public void A_tolerance_Product_Publish_admits_is_valid(string tolerance)
    {
        // Product.Publish admits any fraction from zero to one at its places (ADR-316).
        decimal fraction = decimal.Parse(tolerance, CultureInfo.InvariantCulture);

        Validator.Validate(Valid() with { Unit = "KGM", QuantityTolerance = fraction }).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("KGM", "0.1")]
    [InlineData("KGM", "0.005")]
    [InlineData("C62", "6")]
    [InlineData("GRM", "999")]
    public void A_listed_unit_and_a_step_within_its_precision_are_valid(string unit, string step)
    {
        Validator
            .Validate(Valid() with { Unit = unit, QuantityStep = decimal.Parse(step, CultureInfo.InvariantCulture) })
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_step_with_no_unit_is_judged_as_a_piece()
    {
        Validator
            .Validate(Valid() with { QuantityStep = 0.5m })
            .Errors.ShouldContain(e => e.PropertyName == nameof(PublishProductCommand.QuantityStep));
    }

    public static TheoryData<string, PublishProductCommand> Invalid() => new()
    {
        // An omitted CommandId binds as Guid.Empty, one shared idempotency key rather than an absent one (§8.5).
        { nameof(PublishProductCommand.CommandId), Valid() with { CommandId = Guid.Empty } },
        { nameof(PublishProductCommand.Name), Valid() with { Name = "" } },
        { nameof(PublishProductCommand.Name), Valid() with { Name = new string('x', 201) } },
        // A key and never a URL (§10.8): past the longest key the BFF mints is not one it minted, and the rule is
        // what stops a URL of any scheme being sent in its place.
        {
            nameof(PublishProductCommand.ImageKey),
            Valid() with { ImageKey = new string('x', ProductImageKeys.LongestDestinationKeyLength + 1) }
        },
        { nameof(PublishProductCommand.ImageKey), Valid() with { ImageKey = "" } },
        { nameof(PublishProductCommand.Amount), Valid() with { Amount = -0.01m } },
        // decimal(19,4)'s integer capacity — past it the write fails at
        // SaveChanges as a 500, which is the wrong blame for bad input.
        { nameof(PublishProductCommand.Amount), Valid() with { Amount = 1_000_000_000_000_000m } },
        // The rounding boundary: Money.Of rounds half-to-even at two places,
        // so this value becomes exactly 1e15 and overflows despite sitting
        // under a naive < 1e15 bound.
        { nameof(PublishProductCommand.Amount), Valid() with { Amount = 999_999_999_999_999.995m } },
        // The same boundary at a currency's own exponent (ADR-067): JPY rounds to whole yen, so .5 reaches 1e15.
        { nameof(PublishProductCommand.Amount), Valid() with { Amount = 999_999_999_999_999.5m, Currency = "JPY" } },
        { nameof(PublishProductCommand.Currency), Valid() with { Currency = "EURO" } },
        { nameof(PublishProductCommand.Currency), Valid() with { Currency = "" } },
        // Three characters is not three letters — "1$?" must be refused here
        // as input, not by Money.Of as a bug (§5.7's division).
        { nameof(PublishProductCommand.Currency), Valid() with { Currency = "1$?" } },
        // .NET's $ anchor matches before a trailing newline; only \z makes
        // "EUR\n" fail here rather than on Money.Of's length guard.
        { nameof(PublishProductCommand.Currency), Valid() with { Currency = "EUR\n" } },
        // Matches alone skips null — the rule needs NotEmpty for a JSON
        // "currency": null to stay a 400 rather than a DomainException.
        { nameof(PublishProductCommand.Currency), Valid() with { Currency = null! } },
        // Product.Publish refuses each as a bug, so each is a 400 here first (ADR-268).
        { nameof(PublishProductCommand.Unit), Valid() with { Unit = "" } },
        { nameof(PublishProductCommand.Unit), Valid() with { Unit = "kgm" } },
        { nameof(PublishProductCommand.QuantityStep), Valid() with { QuantityStep = 0m } },
        { nameof(PublishProductCommand.QuantityStep), Valid() with { QuantityStep = -1m } },
        { nameof(PublishProductCommand.QuantityStep), Valid() with { Unit = "KGM", QuantityStep = 0.0005m } },
        { nameof(PublishProductCommand.QuantityStep), Valid() with { Unit = "C62", QuantityStep = 1.5m } },
        // Past OrderLimits.MaxQuantity no order could carry one step of it (ADR-311).
        { nameof(PublishProductCommand.QuantityStep), Valid() with { QuantityStep = 1000m } },
        // Product.Publish's fraction from zero to one, at its places (ADR-316).
        { nameof(PublishProductCommand.QuantityTolerance), Valid() with { QuantityTolerance = -0.1m } },
        { nameof(PublishProductCommand.QuantityTolerance), Valid() with { QuantityTolerance = 1.0001m } },
        { nameof(PublishProductCommand.QuantityTolerance), Valid() with { QuantityTolerance = 0.12345m } },
        { nameof(PublishProductCommand.TaxCategory), Valid() with { TaxCategory = "Reduced" } },
        { nameof(PublishProductCommand.Description), Valid() with { Description = " " } },
        { nameof(PublishProductCommand.Description), Valid() with { Description = "Walnut\u200Bdesk" } },
        {
            nameof(PublishProductCommand.Description),
            Valid() with { Description = new string('x', Product.MaxDescriptionLength + 1) }
        },
        {
            nameof(PublishProductCommand.Localisations),
            Valid() with { Localisations = [new("de-DE", "Tisch"), new("de-DE", "Schreibtisch")] }
        },
        {
            nameof(PublishProductCommand.Localisations),
            Valid() with
            {
                Localisations =
                [
                    .. Enumerable.Range(0, Product.MaxLocalisations + 1)
                        .Select(i => new LocalisationInput($"x{i}", "A"))
                ]
            }
        },
        { "Localisations[0]", Valid() with { Localisations = [null!] } },
        // Case is the registry's, so a locale has one spelling; $ would admit a trailing line feed, \z does not.
        { "Localisations[0].Locale", Valid() with { Localisations = [new("de-de", "Tisch")] } },
        { "Localisations[0].Locale", Valid() with { Localisations = [new("de-DE\n", "Tisch")] } },
        { "Localisations[0].Locale", Valid() with { Localisations = [new("de-DE-x-private", "Tisch")] } },
        { "Localisations[0].Locale", Valid() with { Localisations = [new("", "Tisch")] } },
        { "Localisations[0].Name", Valid() with { Localisations = [new("de", "")] } },
        { "Localisations[0].Name", Valid() with { Localisations = [new("de", "Tisch\n")] } },
        { "Localisations[0].Name", Valid() with { Localisations = [new("de", new string('x', 201))] } },
        { "Localisations[0].Description", Valid() with { Localisations = [new("de", "Tisch", "\u0007")] } }
    };

    [Fact]
    public void A_description_keeps_its_line_feeds_and_each_tag_shape_is_valid()
    {
        PublishProductCommand command = Valid() with
        {
            Description = "Solid walnut.\nOiled, not lacquered.",
            Localisations =
            [
                new("de", "Schreibtisch", "Massiv.\nGeölt."),
                new("de-AT", "Schreibtisch"),
                new("sr-Latn-RS", "Pisaći sto"),
                new("es-419", "Escritorio"),
                new("zh-Hant", "書桌")
            ]
        };

        Validator.Validate(command).IsValid.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void An_invalid_field_fails_naming_the_field(string field, PublishProductCommand command)
    {
        ValidationResult result = Validator.Validate(command);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(
            f => f.PropertyName == field,
            "the 400's errors extension is field-keyed (§10.5), so the name is the contract");
    }
}
