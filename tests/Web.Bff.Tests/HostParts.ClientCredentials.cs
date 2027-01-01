// Removed with the last of: Catalog, Inventory
namespace Web.Bff.Tests;

internal sealed partial class HostParts
{
    static partial void AddClientCredentials(HostParts parts) => parts.Clients.Add("CachingTokenClient");
}
