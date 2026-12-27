namespace Payments.Domain.Refunds;

/// <summary>Where a <see cref="Refund"/> stands; only an accepted one moves, and once (ADR-258).</summary>
public enum RefundStatus
{
    /// <summary>Decided, and its provider has not said what came of it: money on its way, whether the provider took it
    /// or is still to be asked (<see cref="Refund.AwaitsAnswer"/>).</summary>
    Accepted,
    Succeeded,

    /// <summary>The provider refused it, at once or later; its amount is refundable again.</summary>
    Failed,
}
