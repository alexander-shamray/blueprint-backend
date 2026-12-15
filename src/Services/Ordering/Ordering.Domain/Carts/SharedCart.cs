using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>What was in a customer's cart when they shared it, which nothing changes afterwards.</summary>
/// <remarks>The lines alone: a code and a destination are the sender's own, and no reader is shown them (ADR-355).
/// </remarks>
public sealed class SharedCart
{
    public SharedCartKey Key { get; private set; }

    /// <summary>Whose cart it was, whom no reader is told.</summary>
    public CustomerId Sender { get; private set; }

    public string Currency { get; private set; } = null!;

    public IReadOnlyList<CartLine> Lines { get; private set; } = [];

    public DateTimeOffset ExpiresAt { get; private set; }

    private SharedCart()
    {
    }

    public static SharedCart Of(Cart cart, SharedCartKey key, DateTimeOffset expiresAt) =>
        new()
        {
            Key = key,
            Sender = cart.CustomerId,
            Currency = cart.Currency,
            Lines = cart.Lines,
            ExpiresAt = expiresAt
        };

    public bool IsOpenAt(DateTimeOffset now) => now < ExpiresAt;

    /// <summary>True where sharing the cart again would only make the same link over.</summary>
    public bool Shows(Cart cart) => Currency == cart.Currency && Lines.SequenceEqual(cart.Lines);

    public void KeepUntil(DateTimeOffset expiresAt) => ExpiresAt = expiresAt;
}
