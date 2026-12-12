namespace Ordering.Domain.Orders;

/// <summary>What the customer lets the packer do with a product they did not order (ADR-334).</summary>
/// <remarks>A member added here needs a code in <c>SubstitutionPolicies</c>, which refuses unknowns. A row with no
/// answer reads as the strictest one (ADR-334).</remarks>
public enum SubstitutionPolicy
{
    Refuse,
    Ask,
    Allow
}
