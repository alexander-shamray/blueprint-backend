using Common.Domain;

namespace Inventory.Domain.Locations;

/// <summary>A place stock is kept, which an operator creates and gives the code another system knows it by.</summary>
/// <remarks>
/// Never removed. Created disabled, and nothing enables one yet: stock is still one pool per product, which the
/// migration's one enabled location stands for (ADR-316). It raises nothing, since no other context reads it.
/// </remarks>
public sealed class Location : AggregateRoot<LocationId>
{
    public const int MaxCodeLength = 64;
    public const int MaxNameLength = 100;

    /// <summary>The list is read in one response, so its size is bounded rather than paged (ADR-316).</summary>
    public const int MaxLocations = 1000;

    /// <summary>Unique and never changed, since another system finds the location by it.</summary>
    public string Code { get; private set; }

    public string Name { get; private set; }

    /// <summary>The order in which locations are tried, lowest first; two may share one.</summary>
    public int Rank { get; private set; }

    public bool Enabled { get; private set; }

    // EF Core materialisation only, as Category's.
    private Location()
    {
        Code = null!;
        Name = null!;
    }

    private Location(LocationId id, string code, string name, int rank)
    {
        Id = id;
        Code = code;
        Name = name;
        Rank = rank;
    }

    public static Location Create(string code, string name, int rank)
    {
        // Bug guards: the validator refuses each first (§5.7).
        if (string.IsNullOrWhiteSpace(code) || code.Length > MaxCodeLength)
            throw new DomainException("A location's code is empty or too long.");
        CheckName(name);
        CheckRank(rank);

        return new Location(LocationId.New(), code, name, rank);
    }

    public void Rename(string name)
    {
        CheckName(name);
        Name = name;
    }

    public void Rerank(int rank)
    {
        CheckRank(rank);
        Rank = rank;
    }

    private static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
            throw new DomainException("A location's name is empty or too long.");
    }

    private static void CheckRank(int rank)
    {
        if (rank < 0)
            throw new DomainException("A location's rank cannot be negative.");
    }
}
