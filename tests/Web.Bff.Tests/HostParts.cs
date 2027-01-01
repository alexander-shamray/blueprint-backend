namespace Web.Bff.Tests;

/// <summary>What the host has over each service, by the names the rule suites compare the built host with.</summary>
/// <remarks>Each service adds its own in the file named after it, which goes with it where it is marked (ADR-454).
/// </remarks>
internal sealed partial class HostParts
{
    public static HostParts All { get; } = Read();

    /// <summary>The endpoints that write, as §8.5's rule selects them.</summary>
    public List<string> Writes { get; } = [];

    /// <summary>The endpoints that read, by the names they are mapped under.</summary>
    public List<string> Reads { get; } = [];

    /// <summary>The types that make a synchronous call, as ADR-017's rule finds them.</summary>
    public List<string> Clients { get; } = [];

    /// <summary>Each hop by the name its resilience options are registered under.</summary>
    public List<string> Hops { get; } = [];

    static partial void AddCatalog(HostParts parts);

    static partial void AddClientCredentials(HostParts parts);

    static partial void AddInventory(HostParts parts);

    static partial void AddNotifications(HostParts parts);

    static partial void AddOrdering(HostParts parts);

    private static HostParts Read()
    {
        HostParts parts = new();
        AddCatalog(parts);
        AddClientCredentials(parts);
        AddInventory(parts);
        AddNotifications(parts);
        AddOrdering(parts);

        // The factory's client, which any hop registers.
        if (parts.Hops.Count > 0)
            parts.Clients.Add("HttpClient");

        return parts;
    }
}
