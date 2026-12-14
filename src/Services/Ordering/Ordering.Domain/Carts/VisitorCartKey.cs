namespace Ordering.Domain.Carts;

/// <summary>What a visitor's cart is found by, which is never the secret they hold (ADR-350).</summary>
/// <param name="Hash">The secret's SHA-256, in upper-case hexadecimal.</param>
public readonly record struct VisitorCartKey(string Hash);
