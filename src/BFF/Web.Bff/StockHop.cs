// Removed with: Inventory
namespace Web.Bff;

/// <summary>This host's availability hop to Inventory, named in one place (§9.7, ADR-154).</summary>
/// <remarks>The budget is <see cref="AssistantHop"/>'s.</remarks>
public static class StockHop
{
    /// <summary>Explicit, because the resilience options are registered under a name derived from it.</summary>
    public const string ClientName = "inventory-stock";

    /// <summary>The options name <c>AddStandardResilienceHandler</c> registers this client's options under.</summary>
    public const string ResilienceOptionsName = $"{ClientName}-standard";

    /// <summary>Inventory's gRPC endpoint: plain inside the cluster (§10.1), on its HTTP/2-only port (§9.7).</summary>
    /// <remarks>A literal: the host is the Kubernetes Service name, which does not vary (§15.4).</remarks>
    public static readonly Uri Address = new("http://inventory-api:8081");
}
