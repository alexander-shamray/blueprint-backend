using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Application;
using Common.Domain;

namespace Catalog.Application.Products.PublishProduct;

/// <summary>Thin by §6.4's design; no metric, because this can still roll back or be replayed whole (§6.3).</summary>
public sealed class PublishProductHandler(
    IProductRepository products,
    IProductImageStore images,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<PublishProductCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(PublishProductCommand command, CancellationToken ct)
    {
        // The seller is the principal, never a body field (§11.4); the endpoint's policy guarantees one, and a dispatch
        // with none records none.
        SellerId? seller = currentUser.TryGetId(out Guid caller) ? new SellerId(caller) : null;
        if (seller is null && currentUser.IsAuthenticated)
            return Result.Failure<Guid>(ProductErrors.NoSeller);

        // Before the image, so a refused publication copies nothing.
        if (seller is { } lister && await products.CountListedAsync(lister, ct) >= Product.MaxListedPerSeller)
            return Result.Failure<Guid>(ProductErrors.ListingFull);

        string? thumbnailUrl = null;

        if (command.ImageKey is not null)
        {
            // The key must sit under the caller's own prefix (§10.8), so a seller cannot attach another's upload.
            if (seller is null ||
                !ProductImageKeys.TryParseUploadKey(
                    command.ImageKey,
                    caller,
                    out Guid image,
                    out string extension))
            {
                return Result.Failure<Guid>(ProductErrors.ImageKeyInvalid);
            }

            // Derived from the source key, so a retried publish copies to the same place (§10.8).
            ImageAttachment attachment = await images.AttachAsync(
                command.ImageKey,
                ProductImageKeys.ProductKey(caller, image, extension),
                ProductImageKeys.ContentTypeFor(extension)!,
                ct);

            if (attachment.Outcome == ImageAttachOutcome.NotUploaded)
                return Result.Failure<Guid>(ProductErrors.ImageNotUploaded);
            if (attachment.Outcome == ImageAttachOutcome.NotAnImage)
                return Result.Failure<Guid>(ProductErrors.ImageNotAnImage);

            thumbnailUrl = attachment.Url;
        }

        // Non-null by the validator's NotNull, which runs before any handler (§6.3).
        var product = Product.Publish(
            command.Name,
            thumbnailUrl,
            Money.Of(command.Amount!.Value, command.Currency),
            clock.GetUtcNow(),
            seller,
            command.Unit ?? UnitsOfMeasure.Piece,
            command.QuantityStep ?? Product.DefaultQuantityStep,
            command.QuantityTolerance ?? Product.DefaultQuantityTolerance,
            command.Barcodes,
            command.AccountingName,
            command.MinimumRemainingShelfLifeDays ?? 0,
            command.Description,
            command.Localisations?.Select(l => new ProductLocalisation(l.Locale, l.Name, l.Description)).ToList(),
            command.TaxCategory);

        if (seller is { } owner &&
            command.Barcodes is { } barcodes &&
            await products.FindTakenBarcodeAsync(owner, product.Id, barcodes, ct) is { } taken)
        {
            return Result.Failure<Guid>(ProductErrors.BarcodeTaken(taken));
        }

        products.Add(product);

        return Result.Success(product.Id.Value);
    }
}
