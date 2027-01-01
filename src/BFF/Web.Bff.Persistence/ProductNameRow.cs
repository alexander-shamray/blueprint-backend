// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>A product's name in one locale, of the set Catalog last sent whole (ADR-305).</summary>
public sealed class ProductNameRow
{
    public Guid ProductId { get; private set; }

    public string Locale { get; private set; } = null!;

    public string Name { get; private set; } = null!;
}
