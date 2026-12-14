namespace Ordering.Domain.Carts;

/// <summary>A visitor's cart, to change or to end; the view reads its own way (§6.5).</summary>
public interface IVisitorCartRepository
{
    /// <summary>Holds the row until the unit ends, so the changes of one cart wait for one another and for its merge.
    /// </summary>
    Task<VisitorCart?> GetAsync(VisitorCartKey key, CancellationToken ct);

    void Add(VisitorCart cart);

    void Remove(VisitorCart cart);
}
