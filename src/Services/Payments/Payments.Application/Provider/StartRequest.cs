namespace Payments.Application.Provider;

/// <summary>The payer is the order record's <c>CustomerId</c>, never a field the command carried (ADR-028).</summary>
/// <param name="Payment">The payment's own key, the order's id or that and a sequence (ADR-372).</param>
/// <remarks>Where to return and what to show are the channel's configuration, not the caller's (ADR-234).</remarks>
public sealed record StartRequest(string Payment, Guid OrderId, Guid PayerId, decimal Amount, string Currency)
{
    public string IdempotencyKey => $"start:{Payment}";
}
