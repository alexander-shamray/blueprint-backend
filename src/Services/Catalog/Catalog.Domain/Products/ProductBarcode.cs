using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>One barcode of a <see cref="Product"/>, reached and changed only through it.</summary>
public sealed class ProductBarcode
{
    public const int MaxLength = 64;

    public string Value { get; private set; }

    /// <summary>The seller the barcode is taken for; null once the product is withdrawn, which frees it.</summary>
    /// <remarks>Null too on a product with no seller, whose barcodes compete with nobody's (ADR-283).</remarks>
    public SellerId? TakenFor { get; private set; }

    // EF Core materialisation only, as Product's.
    private ProductBarcode() => Value = null!;

    internal ProductBarcode(string value, SellerId? takenFor)
    {
        // A bug guard: the validator refuses both first (§5.7).
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
            throw new DomainException("A barcode is empty or too long.");

        Value = value;
        TakenFor = takenFor;
    }

    internal void Release() => TakenFor = null;
}
