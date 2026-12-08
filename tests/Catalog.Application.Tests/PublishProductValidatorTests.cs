using Catalog.Application.Products.PublishProduct;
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
        // Product.Publish admits each of these, and no order contract can carry what would be ordered (ADR-268).
        { nameof(PublishProductCommand.Unit), Valid() with { Unit = "KGM" } },
        { nameof(PublishProductCommand.QuantityStep), Valid() with { QuantityStep = 2m } },
        { nameof(PublishProductCommand.QuantityTolerance), Valid() with { QuantityTolerance = 0.1m } },
        { nameof(PublishProductCommand.Unit), Valid() with { Unit = "" } }
    };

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
