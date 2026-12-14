namespace Ordering.Domain.Carts;

/// <summary>As much of where a cart would go as its price may turn on, never a street or a door (ADR-349).</summary>
public sealed record CartDestination(string PostalCode, string City, string Country);
