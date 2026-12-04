namespace Payments.Application.Provider;

/// <summary>The payer is the order record's <c>CustomerId</c>, never a field the command carried (ADR-028).</summary>
/// <remarks>What else a provider is told, where to return and what to show, is the channel's configuration.</remarks>
public sealed record StartRequest(Guid OrderId, Guid PayerId, decimal Amount, string Currency)
{
    public string IdempotencyKey => $"start:{OrderId}";
}
