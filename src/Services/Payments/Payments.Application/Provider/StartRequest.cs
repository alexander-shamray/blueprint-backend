namespace Payments.Application.Provider;

/// <summary>The payer is the order record's <c>CustomerId</c>, never a field the command carried (ADR-028).</summary>
/// <remarks>Where to return and what to show are the channel's configuration, not the caller's (ADR-233).</remarks>
public sealed record StartRequest(Guid OrderId, Guid PayerId, decimal Amount, string Currency)
{
    public string IdempotencyKey => $"start:{OrderId}";
}
