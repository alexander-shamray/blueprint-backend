using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing;

/// <summary>The claim as the two packing reads show it: whose it is, and never who (ADR-330).</summary>
internal static class PackingClaimColumns
{
    public const string Caller = "caller";

    public const string Another = "another";

    /// <summary><see cref="Order.PackerAt"/> in SQL, over <c>@Caller</c> and <c>@ClaimedAfter</c>.</summary>
    public const string Select =
        $"""
            ClaimedBy =
                CASE
                    WHEN o.PackingClaimedAt IS NULL OR o.PackingClaimedAt <= @ClaimedAfter THEN NULL
                    WHEN o.PackingClaimedBy = @Caller THEN '{Caller}'
                    ELSE '{Another}'
                END,
            ClaimedAt = CASE WHEN o.PackingClaimedAt > @ClaimedAfter THEN o.PackingClaimedAt END
        """;
}
