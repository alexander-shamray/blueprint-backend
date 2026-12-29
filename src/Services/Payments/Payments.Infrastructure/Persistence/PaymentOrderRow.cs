namespace Payments.Infrastructure.Persistence;

/// <summary>Mapped only so <c>migrations add</c> emits <see cref="SqlPaymentOrderStore"/>'s table.</summary>
internal sealed class PaymentOrderRow
{
    public Guid OrderId { get; set; }
    public Guid? CustomerId { get; set; }
    public decimal? TotalAmount { get; set; }
    public decimal? AuthorisationAmount { get; set; }
    public string? Currency { get; set; }
    public DateTimeOffset? PlacedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public int? Revision { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public int Attempt { get; set; } = 1;
    public int? EndedAttempt { get; set; }
    public DateTimeOffset? AttemptEndedAt { get; set; }
    public string? Channel { get; set; }
    public string ErasedUnder { get; set; } = "[]";
}
