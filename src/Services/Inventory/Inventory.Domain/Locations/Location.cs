using Common.Domain;

namespace Inventory.Domain.Locations;

/// <summary>A place stock is kept, which an operator creates and gives the code another system knows it by.</summary>
/// <remarks>
/// Never removed, created disabled and raising nothing (ADR-317), and created <c>Local</c>, never confirmed. The ledger
/// writes <see cref="Enabled"/>, since the levels it moves are recomputed in that statement's transaction (ADR-321).
/// </remarks>
public sealed class Location : AggregateRoot<LocationId>
{
    public const int MaxCodeLength = 64;
    public const int MaxNameLength = 100;

    /// <summary>The list is read in one response, so its size is bounded rather than paged (ADR-317).</summary>
    public const int MaxLocations = 1000;

    /// <summary>
    /// How recently an external location's stock must have been confirmed for it to be enabled; a constant until a
    /// deployment has a reason to differ (§15.4, ADR-321).
    /// </summary>
    public static readonly TimeSpan EnableMaxAge = TimeSpan.FromMinutes(10);

    /// <summary>Unique and never changed, since another system finds the location by it.</summary>
    public string Code { get; private set; }

    public string Name { get; private set; }

    /// <summary>The order in which locations are tried, lowest first; two may share one.</summary>
    public int Rank { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>Who owns the quantity on hand; changed only while nothing there is open (ADR-321).</summary>
    public StockSource StockSource { get; private set; }

    /// <summary>When an import last confirmed the location's stock; absent until one has.</summary>
    public DateTimeOffset? StockAsOf { get; private set; }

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

    /// <summary>
    /// Whether the location may start counting: an external one only on figures confirmed within
    /// <see cref="EnableMaxAge"/> of <paramref name="now"/> (ADR-321).
    /// </summary>
    public bool MayEnable(DateTimeOffset now) =>
        StockSource == StockSource.Local || (StockAsOf is { } asOf && now - asOf <= EnableMaxAge);

    /// <summary>Hands the quantity on hand to another owner, whose figures are then not yet confirmed.</summary>
    public void ChangeStockSource(StockSource source)
    {
        // Bug guard: the handler refuses an enabled location first (ADR-321).
        if (Enabled)
            throw new DomainException("An enabled location's stock source cannot change.");
        if (source == StockSource)
            return;

        StockSource = source;
        StockAsOf = null;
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
