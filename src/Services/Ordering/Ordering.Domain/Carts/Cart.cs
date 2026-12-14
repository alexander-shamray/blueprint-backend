using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>What a customer means to order, kept until they order it, empty it or leave it.</summary>
/// <remarks>No aggregate root, so the order it becomes may empty it in its own transaction (§6.3, ADR-349).</remarks>
public sealed class Cart
{
    public CustomerId CustomerId { get; private set; }

    /// <summary>What the customer is shown prices in; a line holds none, so it may change under them.</summary>
    public string Currency { get; private set; } = null!;

    /// <summary>Moves with every change and with nothing else, so two equal ones show the same cart.</summary>
    public long Version { get; private set; }

    /// <summary>What an abandoned cart's age is counted from.</summary>
    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>One a product, in the order they were added.</summary>
    public IReadOnlyList<CartLine> Lines { get; private set; } = [];

    /// <summary>What the customer typed in for a discount, each once; the pricing step judges them.</summary>
    public IReadOnlyList<string> Codes { get; private set; } = [];

    public CartDestination? Destination { get; private set; }

    // EF materialises through this; the factory below is the only way to a new one.
    private Cart()
    {
    }

    public static Cart Open(CustomerId customer, string currency, DateTimeOffset now) =>
        new()
        {
            CustomerId = customer,
            Currency = Normalised(currency),
            ChangedAt = now
        };

    /// <summary>Sets a product's quantity, whatever it was, so a repeat changes nothing.</summary>
    public void Set(ProductId product, decimal quantity, string currency, DateTimeOffset now)
    {
        if (quantity <= 0)
            throw new DomainException("A cart line needs a quantity above zero.");

        CartLine line = new(product, quantity);
        IReadOnlyList<CartLine> lines = Holds(product)
            ? [.. Lines.Select(l => l.Product == product ? line : l)]
            : [.. Lines, line];

        Become(Normalised(currency), lines, Codes, Destination, now);
    }

    public void Remove(ProductId product, DateTimeOffset now) =>
        Become(Currency, [.. Lines.Where(l => l.Product != product)], Codes, Destination, now);

    /// <summary>Replaces everything the price turns on beside the lines.</summary>
    public void SetTerms(
        string currency,
        IEnumerable<string> codes,
        CartDestination? destination,
        DateTimeOffset now) =>
        Become(Normalised(currency), Lines, [.. codes.Distinct()], destination, now);

    /// <summary>Keeps the row, so the next cart's versions go on from this one's.</summary>
    public void Empty(DateTimeOffset now) => Become(Currency, [], [], null, now);

    public bool Holds(ProductId product) => Lines.Any(l => l.Product == product);

    /// <summary>True where nothing has changed since that version and these, in any order, are what it holds.</summary>
    public bool IsAt(long version, IEnumerable<CartLine> lines) =>
        Version == version && lines.ToHashSet().SetEquals(Lines);

    private void Become(
        string currency,
        IReadOnlyList<CartLine> lines,
        IReadOnlyList<string> codes,
        CartDestination? destination,
        DateTimeOffset now)
    {
        // A cart just opened is at zero, the version of no cart, so its first change counts whatever it sets.
        if (Version > 0
            && currency == Currency
            && lines.SequenceEqual(Lines)
            && codes.SequenceEqual(Codes)
            && destination == Destination)
        {
            return;
        }

        Currency = currency;
        Lines = lines;
        Codes = codes;
        Destination = destination;
        Version++;
        ChangedAt = now;
    }

    private static string Normalised(string currency) => Money.Zero(currency).Currency;
}
