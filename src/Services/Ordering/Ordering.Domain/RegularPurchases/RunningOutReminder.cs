using Common.Domain;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases.Events;

namespace Ordering.Domain.RegularPurchases;

/// <summary>When one customer is next due a reminder that something is running out, and which purchases they have had
/// one for (ADR-364).</summary>
/// <remarks>Apart from the profile, which is replaced whole at each derivation and would lose it (ADR-353).</remarks>
public sealed class RunningOutReminder : AggregateRoot<CustomerId>
{
    /// <summary>When the first purchase not reminded of starts to run out; null while there is none.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>The latest purchase followed, which the row's age is counted from.</summary>
    public DateTimeOffset LastBoughtAt { get; private set; }

    /// <summary>One a product of the profile at most, so it grows no longer than the profile.</summary>
    public IReadOnlyList<RemindedPurchase> Reminded { get; private set; } = [];

    // EF Core materialisation only (§5.4).
    private RunningOutReminder()
    {
    }

    public static RunningOutReminder For(CustomerId customer) => new() { Id = customer };

    /// <summary>Takes the profile as it was derived again: the next reminder is due by what it holds now.</summary>
    public void Follow(IReadOnlyList<RegularPurchase> purchases, TimeSpan ahead)
    {
        if (purchases.Count == 0)
            throw new DomainException("A customer with no regular purchases has no reminder to follow them.");

        RemindedPurchase[] kept = [.. Reminded.Where(r => purchases.Any(p => p.Product == r.Product))];

        // Replaced only when one goes, so a derivation that moves nothing writes nothing.
        if (kept.Length != Reminded.Count)
            Reminded = kept;

        LastBoughtAt = purchases.Max(p => p.LastBoughtAt);
        DueAt = purchases
            .Where(p => !IsReminded(p))
            .Select(p => (DateTimeOffset?)p.RunningOutFrom(ahead))
            .Min();
    }

    /// <summary>Raises one reminder for every purchase newly running out, however many, and none for a purchase it
    /// has reminded of or that has lapsed.</summary>
    /// <param name="erasedUnder">The erasure requests the customer was already under (ADR-099).</param>
    public void Remind(
        IReadOnlyList<RegularPurchase> purchases,
        TimeSpan ahead,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset now)
    {
        RegularPurchase[] due = [.. purchases.Where(p => !IsReminded(p) && p.RunningOutFrom(ahead) <= now)];

        if (due.Length > 0)
        {
            Reminded =
            [
                .. Reminded.Where(r => due.All(p => p.Product != r.Product)),
                .. due.Select(p => new RemindedPurchase(p.Product, p.LastBoughtAt))
            ];
        }

        if (due.Any(p => p.SupplyAt(now, ahead) == Supply.RunningOut))
            Raise(new RegularPurchasesRunningOutDomainEvent(Guid.CreateVersion7(), Id, erasedUnder, now));

        Follow(purchases, ahead);
    }

    // By date and not equality: a cancelled order takes the last purchase back to one before it.
    private bool IsReminded(RegularPurchase purchase) =>
        Reminded.Any(r => r.Product == purchase.Product && r.BoughtAt >= purchase.LastBoughtAt);
}

/// <summary>A purchase the customer needs no reminder of any more: they had it, or it lapsed first.</summary>
public sealed record RemindedPurchase(ProductId Product, DateTimeOffset BoughtAt);
