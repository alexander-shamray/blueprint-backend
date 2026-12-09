using Catalog.Application.Products.SetAttributes;
using Catalog.Domain.Products;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-295's bounds on the card's attributes, each a field-keyed 400 (§10.5).</summary>
public class SetAttributesValidatorTests
{
    private static readonly SetAttributesValidator Validator = new();

    private static SetAttributesCommand Valid() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Hollow Oak", "Walnut.\nBrass.", 250m, "GRM", 365);

    [Fact]
    public void A_command_at_its_bounds_passes()
    {
        Validator.Validate(Valid()).IsValid.ShouldBeTrue();
        Validator
            .Validate(
                Valid() with
                {
                    Brand = null,
                    Composition = null,
                    NetContentAmount = null,
                    NetContentUnit = null,
                    ShelfLifeDays = null
                })
            .IsValid.ShouldBeTrue("every member clears with a null");
        Validator
            .Validate(
                Valid() with
                {
                    Brand = new string('b', Product.MaxBrandLength),
                    Composition = new string('c', Product.MaxCompositionLength),
                    NetContentAmount = NetContent.MaxAmount,
                    NetContentUnit = NetContent.Litre,
                    ShelfLifeDays = Product.MaxShelfLifeDays
                })
            .IsValid.ShouldBeTrue();
        Validator.Validate(Valid() with { NetContentAmount = 0.001m, ShelfLifeDays = 1 }).IsValid.ShouldBeTrue();
    }

    public static TheoryData<string, SetAttributesCommand> Invalid() => new()
    {
        // An omitted CommandId binds as Guid.Empty, one shared idempotency key rather than an absent one (§8.5).
        { "CommandId", Valid() with { CommandId = Guid.Empty } },
        { "ProductId", Valid() with { ProductId = Guid.Empty } },
        { "Brand", Valid() with { Brand = " " } },
        { "Brand", Valid() with { Brand = "Hollow\nOak" } },
        { "Brand", Valid() with { Brand = new string('b', Product.MaxBrandLength + 1) } },
        { "Composition", Valid() with { Composition = "" } },
        { "Composition", Valid() with { Composition = "Walnut\u200B" } },
        { "Composition", Valid() with { Composition = new string('c', Product.MaxCompositionLength + 1) } },
        { "NetContentAmount", Valid() with { NetContentAmount = null } },
        { "NetContentAmount", Valid() with { NetContentAmount = 0m } },
        { "NetContentAmount", Valid() with { NetContentAmount = 0.0005m } },
        { "NetContentAmount", Valid() with { NetContentAmount = NetContent.MaxAmount + 1 } },
        { "NetContentUnit", Valid() with { NetContentUnit = null } },
        { "NetContentUnit", Valid() with { NetContentUnit = "C62" } },
        { "NetContentUnit", Valid() with { NetContentUnit = "grm" } },
        { "ShelfLifeDays", Valid() with { ShelfLifeDays = 0 } },
        { "ShelfLifeDays", Valid() with { ShelfLifeDays = Product.MaxShelfLifeDays + 1 } }
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void An_invalid_command_is_refused_on_its_field(string field, SetAttributesCommand command)
    {
        Validator.Validate(command).Errors.ShouldContain(e => e.PropertyName == field);
    }
}
