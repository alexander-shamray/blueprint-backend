using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetShelfLifeMargin;
using Catalog.Domain.Products;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-283's bounds, on the command that sets them all and on the two that share a part of them.</summary>
public class IdentifyProductValidatorTests
{
    private static readonly IdentifyProductValidator Validator = new();

    private static readonly SetShelfLifeMarginValidator MarginValidator = new();

    private static readonly PublishProductValidator PublishValidator = new();

    private static IdentifyProductCommand Valid() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "000-1742", "DESK WAL", ["4006381333931"]);

    private static SetShelfLifeMarginCommand Margin() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), 5);

    private static PublishProductCommand Publish() =>
        new(Guid.CreateVersion7(), "Walnut desk", null, 19.99m, "EUR");

    [Fact]
    public void A_command_at_its_bounds_passes()
    {
        Validator.Validate(Valid()).IsValid.ShouldBeTrue();
        Validator.Validate(Valid() with { ExternalId = null, AccountingName = null, Barcodes = [] })
            .IsValid.ShouldBeTrue("a product need not be bound, named or coded");
        Validator
            .Validate(
                Valid() with
                {
                    ExternalId = new string('x', Product.MaxExternalIdLength),
                    AccountingName = new string('x', PublishProductValidator.MaxNameLength),
                    Barcodes =
                    [
                        .. Enumerable
                            .Range(0, Product.MaxBarcodes)
                            .Select(i => $"{i}".PadLeft(ProductBarcode.MaxLength, '0'))
                    ]
                })
            .IsValid.ShouldBeTrue();
        MarginValidator.Validate(Margin()).IsValid.ShouldBeTrue();
        MarginValidator.Validate(Margin() with { Days = 0 }).IsValid.ShouldBeTrue();
        MarginValidator.Validate(Margin() with { Days = Product.MaxShelfLifeMarginDays }).IsValid.ShouldBeTrue();
    }

    public static TheoryData<string, IdentifyProductCommand> Invalid() => new()
    {
        // An omitted CommandId binds as Guid.Empty, one shared idempotency key rather than an absent one (§8.5).
        { "CommandId", Valid() with { CommandId = Guid.Empty } },
        { "ProductId", Valid() with { ProductId = Guid.Empty } },
        { "ExternalId", Valid() with { ExternalId = "" } },
        { "ExternalId", Valid() with { ExternalId = "000-1742 " } },
        { "ExternalId", Valid() with { ExternalId = "000\u200B1742" } },
        { "ExternalId", Valid() with { ExternalId = new string('x', Product.MaxExternalIdLength + 1) } },
        { "AccountingName", Valid() with { AccountingName = " " } },
        {
            "AccountingName",
            Valid() with { AccountingName = new string('x', PublishProductValidator.MaxNameLength + 1) }
        },
        // An omitted set is refused, not read as an empty one that clears the product's.
        { "Barcodes", Valid() with { Barcodes = null } },
        { "Barcodes", Valid() with { Barcodes = [""] } },
        { "Barcodes", Valid() with { Barcodes = [null!] } },
        { "Barcodes", Valid() with { Barcodes = [" 1"] } },
        { "Barcodes", Valid() with { Barcodes = ["1", new string('1', ProductBarcode.MaxLength + 1)] } },
        {
            "Barcodes",
            Valid() with { Barcodes = [.. Enumerable.Range(0, Product.MaxBarcodes + 1).Select(i => $"{i}")] }
        }
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void An_invalid_command_is_refused_on_its_field(string field, IdentifyProductCommand command)
    {
        Validator.Validate(command).Errors.ShouldContain(e => e.PropertyName == field);
    }

    [Fact]
    public void Barcodes_over_their_cap_are_not_read_one_by_one()
    {
        IdentifyProductCommand command = Valid() with
        {
            Barcodes = [.. Enumerable.Repeat("", Product.MaxBarcodes + 1)]
        };

        Validator.Validate(command).Errors.ShouldHaveSingleItem().ErrorMessage.ShouldContain("at most");
    }

    public static TheoryData<string, SetShelfLifeMarginCommand> InvalidMargin() => new()
    {
        { "CommandId", Margin() with { CommandId = Guid.Empty } },
        { "ProductId", Margin() with { ProductId = Guid.Empty } },
        { "Days", Margin() with { Days = null } },
        { "Days", Margin() with { Days = -1 } },
        { "Days", Margin() with { Days = Product.MaxShelfLifeMarginDays + 1 } }
    };

    [Theory]
    [MemberData(nameof(InvalidMargin))]
    public void An_invalid_margin_is_refused_on_its_field(string field, SetShelfLifeMarginCommand command)
    {
        MarginValidator.Validate(command).Errors.ShouldContain(e => e.PropertyName == field);
    }

    public static TheoryData<string, PublishProductCommand> InvalidPublish() => new()
    {
        { "Barcodes", Publish() with { Barcodes = [""] } },
        { "AccountingName", Publish() with { AccountingName = " " } },
        { "MinimumRemainingShelfLifeDays", Publish() with { MinimumRemainingShelfLifeDays = -1 } }
    };

    [Theory]
    [MemberData(nameof(InvalidPublish))]
    public void A_publish_is_held_to_the_same_bounds(string field, PublishProductCommand command)
    {
        PublishValidator.Validate(command).Errors.ShouldContain(e => e.PropertyName == field);
    }
}
