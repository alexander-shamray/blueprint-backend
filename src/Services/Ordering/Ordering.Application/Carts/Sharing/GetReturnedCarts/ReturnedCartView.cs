namespace Ordering.Application.Carts.Sharing.GetReturnedCarts;

/// <summary>One returned copy, and nothing of who returned it (ADR-355).</summary>
public sealed record ReturnedCartView(
    Guid Id,
    DateTimeOffset ReturnedAt,
    IReadOnlyList<ReturnedDifferenceView> Differences);

/// <param name="ProductName">Null where no event that names it has reached Ordering.</param>
/// <param name="Shared">What was shared; null for a product the recipient added.</param>
/// <param name="Returned">What came back, and what applying it sets; null for one they took out.</param>
/// <param name="InCart">What the caller's cart holds now, which may have moved since; null for nothing.</param>
public sealed record ReturnedDifferenceView(
    Guid ProductId,
    string? ProductName,
    string Unit,
    decimal? Shared,
    decimal? Returned,
    decimal? InCart);
