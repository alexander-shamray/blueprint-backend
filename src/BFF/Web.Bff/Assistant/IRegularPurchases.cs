namespace Web.Bff.Assistant;

/// <summary>What a photo scan asks of the customer's regular purchases (ADR-369).</summary>
/// <remarks>Registered by the service that keeps them; without one a scan finds products alone (ADR-454).</remarks>
public interface IRegularPurchases
{
    /// <summary>The products by name, the soonest to run out first, and what became of the read.</summary>
    Task<(RegularPurchasesRead Read, IReadOnlyList<RegularProduct> Products)> ReadAsync(CancellationToken ct);
}

/// <summary>A product the customer buys regularly, as a scan looks for it.</summary>
public sealed record RegularProduct(Guid ProductId, string Name);
