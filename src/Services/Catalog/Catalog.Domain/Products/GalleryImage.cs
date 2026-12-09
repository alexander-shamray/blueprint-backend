using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>One image of a <see cref="Product"/>'s gallery: its key, public URL and place (ADR-300).</summary>
public sealed class GalleryImage
{
    /// <summary>The object's key under <c>products/</c>, which a later set names to keep the image.</summary>
    public string Key { get; private set; }

    public string Url { get; private set; }

    /// <summary>From zero, the order a product's page shows the gallery in.</summary>
    public int Position { get; private set; }

    // EF Core materialisation only, as Product's.
    private GalleryImage()
    {
        Key = null!;
        Url = null!;
    }

    public GalleryImage(string key, string url)
    {
        // Bug guards: the handler builds both from a key it checked (§5.7).
        if (string.IsNullOrWhiteSpace(key))
            throw new DomainException("A gallery image must have a key.");
        if (string.IsNullOrWhiteSpace(url))
            throw new DomainException("A gallery image must have a URL.");

        Key = key;
        Url = url;
    }

    /// <summary>True if the image was elsewhere.</summary>
    internal bool MoveTo(int position)
    {
        bool moved = position != Position;
        Position = position;
        return moved;
    }
}
