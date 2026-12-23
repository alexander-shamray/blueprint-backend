namespace Payments.Infrastructure.Persistence;

/// <summary>Mapped only so <c>migrations add</c> emits <see cref="SqlPaymentOrderStore"/>'s second table.</summary>
internal sealed class PaymentSupplementRow
{
    public Guid OrderId { get; set; }
    public int Sequence { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public int? AppliedRevision { get; set; }
}
