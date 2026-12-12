namespace Inventory.Api;

/// <summary>§11.4's vocabulary, each permission validated here per §11.3.</summary>
public static class InventoryPermissions
{
    /// <summary>An operator's, which the gateway's route asks for too (§10.2).</summary>
    public const string Admin = "inventory:admin";

    /// <summary>A service's, to set the figures of a location another system counts (ADR-332).</summary>
    public const string Import = "inventory:import";
}
