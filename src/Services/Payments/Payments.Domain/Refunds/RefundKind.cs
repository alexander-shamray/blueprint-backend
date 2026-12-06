namespace Payments.Domain.Refunds;

/// <summary>What a <see cref="Refund"/> row undid: a hold released, or money taken and sent back (ADR-258).</summary>
public enum RefundKind
{
    /// <summary>An authorisation released on its order's cancellation; no money was taken, so none is summed.</summary>
    Void,

    /// <summary>Money a provider took, returned in whole or in part under the row's own id.</summary>
    Refund,
}
