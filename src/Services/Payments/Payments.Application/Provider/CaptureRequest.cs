namespace Payments.Application.Provider;

/// <summary>One capture per order, so the order keys it.</summary>
public sealed record CaptureRequest(Guid OrderId, string Reference, decimal Amount, string Currency)
{
    public string IdempotencyKey => $"capture:{OrderId}";
}
