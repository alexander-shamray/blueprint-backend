namespace Payments.Application.Provider;

/// <summary>One capture per payment, so the payment keys it.</summary>
public sealed record CaptureRequest(string Payment, string Reference, decimal Amount, string Currency)
{
    public string IdempotencyKey => $"capture:{Payment}";
}
