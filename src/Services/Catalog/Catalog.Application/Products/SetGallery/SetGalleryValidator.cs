using Catalog.Domain.Products;
using Common.Application;
using FluentValidation;

namespace Catalog.Application.Products.SetGallery;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class SetGalleryValidator : AbstractValidator<SetGalleryCommand>
{
    public SetGalleryValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.ProductId).NotEmpty();

        // Keys and never URLs, bounded as the publish's is; whose each one is, is the handler's (§10.8).
        RuleFor(x => x.ImageKeys)
            .NotNull()
            .Must(keys => keys is null || keys.Count <= Product.MaxGalleryImages)
            .WithMessage($"'{{PropertyName}}' must hold at most {Product.MaxGalleryImages} images.")
            .Must(keys => keys is null || keys.Distinct(StringComparer.Ordinal).Count() == keys.Count)
            .WithMessage("'{PropertyName}' must name each image once.");
        RuleForEach(x => x.ImageKeys)
            .NotEmpty()
            .MaximumLength(ProductImageKeys.LongestDestinationKeyLength);
    }
}
