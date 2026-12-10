namespace Catalog.Infrastructure.Search;

/// <summary>A product's names as a change to ADR-306's index carries them, and whether the listing shows it.</summary>
public sealed record ProductNames(Guid Id, bool Listed, IReadOnlyList<string> Names);
