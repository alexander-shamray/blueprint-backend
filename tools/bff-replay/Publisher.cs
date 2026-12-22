using Common.Infrastructure.Outbox;

namespace BffReplay;

/// <summary>A service whose outbox holds some of ADR-051's events, read by an operator's login.</summary>
/// <param name="Optional">A deployment may run without it, so a replay without its key reads the others.</param>
public sealed record Publisher(string Name, string Schema, bool Optional = false)
{
    /// <summary>The five, each by the schema its service's context maps the outbox to.</summary>
    public static readonly IReadOnlyList<Publisher> All =
    [
        new("Catalog", "catalog"),
        new("Ordering", "ordering"),
        new("Payments", "payments"),
        new("Shipping", "shipping"),
        new("Receipts", "receipts", Optional: true)
    ];

    /// <summary>The environment key its read-only connection is taken from.</summary>
    public string Key => $"ConnectionStrings__{Name}Outbox";

    /// <summary>What every version of its contracts is under, which selects its share of the events (§9.2).</summary>
    public string ContractNamespace => $"Common.Contracts.{Name}.V";

    /// <summary>Its outbox, delimited by the type every service registers its own with (§9.4).</summary>
    public string Outbox => new OutboxTable(Schema).QualifiedName;
}

/// <summary>A publisher beside the connection string that reads its outbox.</summary>
public sealed record PublisherConnection(Publisher Publisher, string ConnectionString);
