namespace Ordering.Domain.Carts;

/// <summary>The cart of somebody who has not signed in, whom nothing on it names (ADR-350).</summary>
public sealed class VisitorCart : CartState
{
    public VisitorCartKey Key { get; private set; }

    private VisitorCart()
    {
    }

    public static VisitorCart Open(VisitorCartKey key, string currency, DateTimeOffset now)
    {
        VisitorCart cart = new() { Key = key };
        cart.Begin(currency, now);

        return cart;
    }
}
