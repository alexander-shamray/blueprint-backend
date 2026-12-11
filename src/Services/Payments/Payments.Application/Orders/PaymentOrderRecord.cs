using Payments.Domain.Orders;

namespace Payments.Application.Orders;

public sealed record PaymentOrderRecord(
    OrderId OrderId,
    Guid? CustomerId,
    decimal? TotalAmount,
    string? Currency,
    DateTimeOffset? PlacedAt,
    DateTimeOffset? CancelledAt,
    decimal? AuthorisationAmount = null,
    int? Revision = null)
{
    /// <summary>What <c>AuthorisePayment</c> must ask for: the stored authorisation amount, or the total on a record
    /// older than it (ADR-315).</summary>
    public decimal? AmountToAuthorise => AuthorisationAmount ?? TotalAmount;

    public bool IsPlaced => PlacedAt is not null;
    public bool IsCancelled => CancelledAt is not null;
}
