namespace Ordering.Domain.Orders;

/// <summary>Who asked for a cancellation, beside <see cref="CancellationReason"/>, which says why.</summary>
/// <remarks>Recorded, not enforced: a reason is only what somebody asserted, so this tells §9.6 who asked.</remarks>
public enum CancellationOrigin
{
    /// <summary>A request with a principal behind it, through §11.4's endpoint.</summary>
    /// <remarks>The zero value, so an origin nobody set makes §9.6's missing-instance branch fault (§11.4).</remarks>
    User,

    /// <summary>§9.6's saga compensating, a picking service that found nothing (ADR-394), or a held price's end, a
    /// customer's decline included (ADR-420); named for the actor, where <c>CommandOrigin</c> names the path.</summary>
    Workflow
}
