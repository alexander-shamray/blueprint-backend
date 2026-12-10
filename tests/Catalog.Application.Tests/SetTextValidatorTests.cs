using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetText;
using Catalog.Domain.Products;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>Publication's text rules on an edit, each a field-keyed 400 (§10.5, ADR-304).</summary>
public class SetTextValidatorTests
{
    private static readonly SetTextValidator Validator = new();

    private static SetTextCommand Valid() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Walnut desk", "Oiled.\nBrass.", [new("de-DE", "Tisch")]);

    [Fact]
    public void A_command_at_its_bounds_passes()
    {
        Validator.Validate(Valid()).IsValid.ShouldBeTrue();
        Validator.Validate(Valid() with { Description = null, Localisations = [] })
            .IsValid.ShouldBeTrue("a null description and no localisation clear both");
        Validator
            .Validate(
                Valid() with
                {
                    Name = new string('n', PublishProductValidator.MaxNameLength),
                    Description = new string('d', Product.MaxDescriptionLength)
                })
            .IsValid.ShouldBeTrue();
    }

    public static TheoryData<string, SetTextCommand> Invalid() => new()
    {
        // An omitted CommandId binds as Guid.Empty, one shared idempotency key rather than an absent one (§8.5).
        { "CommandId", Valid() with { CommandId = Guid.Empty } },
        { "ProductId", Valid() with { ProductId = Guid.Empty } },
        { "Name", Valid() with { Name = null! } },
        { "Name", Valid() with { Name = " " } },
        { "Name", Valid() with { Name = "Walnut\ndesk" } },
        { "Name", Valid() with { Name = new string('n', PublishProductValidator.MaxNameLength + 1) } },
        { "Description", Valid() with { Description = "Oiled​" } },
        { "Description", Valid() with { Description = new string('d', Product.MaxDescriptionLength + 1) } },
        { "Localisations", Valid() with { Localisations = null } },
        { "Localisations", Valid() with { Localisations = [new("de-DE", "Tisch"), new("de-DE", "Schreibtisch")] } },
        { "Localisations[0].Locale", Valid() with { Localisations = [new("de-de", "Tisch")] } },
        { "Localisations[0].Name", Valid() with { Localisations = [new("de-DE", " ")] } }
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void An_invalid_command_is_refused_on_its_field(string field, SetTextCommand command)
    {
        Validator.Validate(command).Errors.ShouldContain(e => e.PropertyName == field);
    }
}
