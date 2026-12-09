using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetGallery;

/// <summary>Loads, checks the caller owns the product (§11.4), attaches each new upload and sets the gallery.</summary>
public sealed class SetGalleryHandler(
    IProductRepository products,
    IProductImageStore images,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<SetGalleryCommand, Result>
{
    public async Task<Result> HandleAsync(SetGalleryCommand command, CancellationToken ct)
    {
        // Before the load, so a concurrent set waits and then reads this one's gallery: a set changes only the
        // gallery's rows, which the product's row version never checks (ADR-300).
        await products.LockAsync(new ProductId(command.ProductId), ct);

        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;
        Dictionary<string, GalleryImage> held = product.Gallery.ToDictionary(i => i.Key, StringComparer.Ordinal);

        // A key's shape, prefix and place in the gallery are judged before any copy; only the store's own two
        // refusals come after one (ADR-300). Non-null by the validator (§6.3); the owner is the caller, so the
        // caller's prefix is the seller's.
        List<string> destinations = [];
        List<(string Key, string Destination, string Extension)> uploads = [];
        foreach (string key in command.ImageKeys!)
        {
            if (held.ContainsKey(key))
            {
                destinations.Add(key);
                continue;
            }

            if (!ProductImageKeys.TryParseUploadKey(key, currentUser.Id, out Guid image, out string extension))
                return Result.Failure(ProductErrors.ImageKeyInvalid);

            // Derived from the source key, so a retried set copies to the same place (§10.8).
            string destination = ProductImageKeys.ProductKey(currentUser.Id, image, extension);
            destinations.Add(destination);
            uploads.Add((key, destination, extension));
        }

        // An upload and the key it was attached under name one image, which the gallery holds once.
        if (destinations.Distinct(StringComparer.Ordinal).Count() != destinations.Count)
            return Result.Failure(ProductErrors.GalleryImageRepeated);

        Dictionary<string, GalleryImage> attached = new(StringComparer.Ordinal);
        foreach ((string key, string destination, string extension) in uploads)
        {
            ImageAttachment attachment = await images.AttachAsync(
                key,
                destination,
                ProductImageKeys.ContentTypeFor(extension)!,
                ct);

            if (attachment.Outcome == ImageAttachOutcome.NotUploaded)
                return Result.Failure(ProductErrors.ImageNotUploaded);
            if (attachment.Outcome == ImageAttachOutcome.NotAnImage)
                return Result.Failure(ProductErrors.ImageNotAnImage);

            attached[key] = new GalleryImage(destination, attachment.Url!);
        }

        List<GalleryImage> gallery =
            [.. command.ImageKeys!.Select(key => held.GetValueOrDefault(key) ?? attached[key])];
        product.SetGallery(gallery, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}
