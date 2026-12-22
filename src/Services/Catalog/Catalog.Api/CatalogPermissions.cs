namespace Catalog.Api;

/// <summary>Catalog's permission vocabulary (§11.4), the contract with the realm's claim mapper (§11.5).</summary>
/// <remarks>
/// A constant, so the policy and the endpoint cannot spell it differently (§11.4). No <c>catalog:read</c>:
/// reading is anonymous, and a permission nothing requires is a name nobody can act on.
/// </remarks>
public static class CatalogPermissions
{
    public const string Write = "catalog:write";

    /// <summary>
    /// The operator's: keep the category tree every seller places products in (ADR-298), and suspend any seller's
    /// product (ADR-301).
    /// </summary>
    public const string Admin = "catalog:admin";

    /// <summary>A service's, to import the records another system owns for the seller it names (ADR-362).</summary>
    public const string Import = "catalog:import";
}
