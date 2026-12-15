using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>A customer's cart, kept until they order it, empty it or leave it (ADR-349).</summary>
public sealed class Cart : CartState
{
    public CustomerId CustomerId { get; private set; }

    /// <summary>The shared cart its lines were taken from, until it is emptied; null for a cart of their own
    /// (ADR-355).</summary>
    public SharedCartKey? CopyOf { get; private set; }

    private Cart()
    {
    }

    public static Cart Open(CustomerId customer, string currency, DateTimeOffset now)
    {
        Cart cart = new() { CustomerId = customer };
        cart.Begin(currency, now);

        return cart;
    }

    /// <summary>Takes a shared cart's lines in place of its own, and keeps all else its price turns on
    /// (ADR-355).</summary>
    public void Adopt(SharedCart shared, DateTimeOffset now)
    {
        bool remarked = CopyOf != shared.Key;
        CopyOf = shared.Key;
        Become(Currency, shared.Lines, Codes, Destination, now, alsoChanged: remarked);
    }

    public override void Empty(DateTimeOffset now)
    {
        bool unmarked = CopyOf is not null;
        CopyOf = null;
        Become(Currency, [], [], null, now, alsoChanged: unmarked);
    }

    /// <summary>Takes in what its customer gathered before they signed in, and says what found no room.</summary>
    /// <remarks>The larger quantity and never the sum, or one basket filled on two devices would double (ADR-350).
    /// </remarks>
    public CartLeftOut Merge(VisitorCart visitor, int maxLines, int maxCodes, DateTimeOffset now)
    {
        Dictionary<ProductId, decimal> gathered = visitor.Lines.ToDictionary(l => l.Product, l => l.Quantity);
        CartLine[] lines =
        [
            .. Lines.Select(l => l with { Quantity = Math.Max(l.Quantity, gathered.GetValueOrDefault(l.Product)) }),
            .. visitor.Lines.Where(l => !Holds(l.Product))
        ];
        string[] codes = [.. Codes.Union(visitor.Codes)];

        Become(
            Currency,
            [.. lines.Take(maxLines)],
            [.. codes.Take(maxCodes)],
            // A copy, since each row's destination is tracked as its own.
            Destination ?? (visitor.Destination is { } heading ? heading with { } : null),
            now);

        return new CartLeftOut([.. lines.Skip(maxLines).Select(l => l.Product)], [.. codes.Skip(maxCodes)]);
    }
}
