namespace Common.Contracts.Catalog.V1;

/// <summary>Every contract writes its envelope out rather than inheriting it (§9.2).</summary>
public sealed record ProductPublished : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }

    public required string Name { get; init; }

    public required string? ThumbnailUrl { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The UN/CEFACT code of the unit <see cref="Amount"/> is the price of one of (ADR-268).</summary>
    /// <remarks>Optional, as the two below are: absent means an older publisher and a piece (§9.2).</remarks>
    public string? Unit { get; init; }

    /// <summary>An ordered quantity is a multiple of it, in <see cref="Unit"/>; absent means one.</summary>
    public decimal? QuantityStep { get; init; }

    /// <summary>How far the packed quantity may pass the ordered one, from zero to one; absent means zero.</summary>
    public decimal? QuantityTolerance { get; init; }

    /// <summary>The category a deployment's tax table rates the product under, in lower-case ASCII letters, digits
    /// and hyphens; absent for the table's default (ADR-337).</summary>
    public string? TaxCategory { get; init; }

    /// <summary>What an external system calls the product; absent for one that is not bound (ADR-283).</summary>
    public string? ExternalId { get; init; }

    /// <summary>The product's barcodes, whole; absent means an older publisher, which says nothing of
    /// them (§9.2, ADR-360).</summary>
    public IReadOnlyList<string>? Barcodes { get; init; }

    /// <summary>The product's name per locale, keyed by tag; <see cref="Name"/> is every other locale's.</summary>
    /// <remarks>Absent means an older publisher and no localisation (ADR-284).</remarks>
    public IReadOnlyDictionary<string, string>? Names { get; init; }
}
