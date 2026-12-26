using Catalog.Application.Products.SetGallery;
using Catalog.Domain.Products;
using Common.Application;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-300's bounds on a gallery, each a field-keyed 400 (§10.5).</summary>
public class SetGalleryValidatorTests
{
    private static readonly SetGalleryValidator Validator = new();

    private static string Key() => ProductImageKeys.UploadKey(Guid.CreateVersion7(), Guid.CreateVersion7(), "webp");

    private static SetGalleryCommand Valid(params string[] images) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), images);

    [Fact]
    public void A_gallery_at_its_bounds_passes()
    {
        Validator.Validate(Valid()).IsValid.ShouldBeTrue("an empty gallery clears it");
        Validator
            .Validate(Valid([.. Enumerable.Range(0, Product.MaxGalleryImages).Select(_ => Key())]))
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void An_omitted_gallery_is_refused_rather_than_read_as_an_empty_one()
    {
        Validator.Validate(Valid() with { ImageKeys = null }).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Too_many_images_one_named_twice_or_an_empty_or_long_key_is_refused()
    {
        string key = Key();

        Validator
            .Validate(Valid([.. Enumerable.Repeat("", Product.MaxGalleryImages + 1)]))
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(SetGalleryCommand.ImageKeys));
        Validator.Validate(Valid(key, key)).IsValid.ShouldBeFalse();
        Validator.Validate(Valid("")).IsValid.ShouldBeFalse();
        Validator
            .Validate(Valid(new string('k', ProductImageKeys.LongestDestinationKeyLength + 1)))
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void An_empty_key_or_product_is_refused()
    {
        Validator.Validate(Valid() with { CommandId = Guid.Empty }).IsValid.ShouldBeFalse();
        Validator.Validate(Valid() with { ProductId = Guid.Empty }).IsValid.ShouldBeFalse();
    }
}
