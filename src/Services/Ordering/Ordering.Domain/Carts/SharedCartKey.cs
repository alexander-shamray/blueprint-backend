namespace Ordering.Domain.Carts;

/// <summary>The secret a shared cart is found by, which its link carries (ADR-355).</summary>
/// <param name="Token">Thirty-two random bytes in base64url, in the one spelling they have.</param>
public readonly record struct SharedCartKey(string Token);
