using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>What one recipient changed in their copy of a shared cart, waiting on its sender.</summary>
/// <remarks>One a recipient and link, so a copy returned again replaces what came back before (ADR-355).</remarks>
public sealed class ReturnedCart
{
    public Guid Id { get; private set; }

    public SharedCartKey Shared { get; private set; }

    public CustomerId Sender { get; private set; }

    /// <summary>Held so that a second return finds the first; the sender is not told it.</summary>
    public CustomerId Recipient { get; private set; }

    /// <summary>When the copy had last changed, so that a repeat of a return brings back nothing settled.</summary>
    /// <remarks>Not its version, which starts again where the cart was deleted as abandoned (ADR-355).</remarks>
    public DateTimeOffset CopyChangedAt { get; private set; }

    /// <summary>What the sender shared in, for a cart opened to apply a difference to.</summary>
    public string Currency { get; private set; } = null!;

    /// <summary>What the sender has neither applied nor ignored yet.</summary>
    public IReadOnlyList<CartDifference> Differences { get; private set; } = [];

    public DateTimeOffset ReturnedAt { get; private set; }

    private ReturnedCart()
    {
    }

    public static ReturnedCart Of(SharedCart shared, Cart copy, DateTimeOffset now)
    {
        ReturnedCart returned = new()
        {
            Id = Guid.CreateVersion7(),
            Shared = shared.Key,
            Sender = shared.Sender,
            Recipient = copy.CustomerId
        };
        returned.Take(shared, copy, now);

        return returned;
    }

    public void Replace(SharedCart shared, Cart copy, DateTimeOffset now)
    {
        if (copy.ChangedAt != CopyChangedAt)
            Take(shared, copy, now);
    }

    /// <summary>Null where the copy did not change the product, or its sender has settled it.</summary>
    public CartDifference? Find(ProductId product) => Differences.FirstOrDefault(d => d.Product == product);

    public void Settle(ProductId product) => Differences = [.. Differences.Where(d => d.Product != product)];

    private void Take(SharedCart shared, Cart copy, DateTimeOffset now)
    {
        CopyChangedAt = copy.ChangedAt;
        Currency = shared.Currency;
        Differences = CartDifference.Between(shared.Lines, copy.Lines);
        ReturnedAt = now;
    }
}
