namespace Payments.Application.Provider;

/// <summary>Keyed by the caller's refund id, since an order may be refunded more than once.</summary>
public sealed record RefundRequest(Guid RefundId, string Reference, decimal Amount, string Currency, string Reason)
{
    public string IdempotencyKey => $"refund:{RefundId}";
}
