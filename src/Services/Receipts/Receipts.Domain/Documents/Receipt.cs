using Common.Domain;
using Receipts.Domain.Orders;

namespace Receipts.Domain.Documents;

/// <summary>A receipt that is due, for a sale or for one refund of it (ADR-354), and what became of it.</summary>
/// <remarks>An entity and no root (§6.3): its <see cref="OrderRecord"/> alone makes one due, and ends one.</remarks>
public sealed class Receipt : Entity<ReceiptId>
{
    private readonly List<ReceiptPayment> _payments = [];

    public OrderId Order { get; private set; }
    public ReceiptKind Kind { get; private set; }

    /// <summary>The refund it is for, and null on a sale's.</summary>
    public Guid? RefundId { get; private set; }

    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public ReceiptState State { get; private set; }
    public DateTimeOffset DueAt { get; private set; }

    /// <summary>When it left <see cref="ReceiptState.Pending"/>, by this service's clock.</summary>
    public DateTimeOffset? EndedAt { get; private set; }

    public string? FiscalReference { get; private set; }

    /// <summary>When the operator says it was issued.</summary>
    public DateTimeOffset? IssuedAt { get; private set; }

    public string? VerificationUrl { get; private set; }
    public string? VerificationCode { get; private set; }

    /// <summary>The fiscal channel's own code, or this service's (ADR-363), for a person.</summary>
    public string? RefusalReason { get; private set; }

    /// <summary>The payments behind <see cref="Amount"/>, which is their sum.</summary>
    public IReadOnlyList<ReceiptPayment> Payments => _payments.AsReadOnly();

    private Receipt() { }

    internal static Receipt ForSale(
        OrderId order,
        decimal total,
        string currency,
        IEnumerable<ReceiptPayment> payments,
        DateTimeOffset now)
    {
        Receipt receipt = new()
        {
            Id = ReceiptId.New(),
            Order = order,
            Kind = ReceiptKind.Sale,
            Amount = total,
            Currency = currency,
            State = ReceiptState.Pending,
            DueAt = now
        };
        receipt._payments.AddRange(payments);
        return receipt;
    }

    internal static Receipt ForRefund(OrderId order, Refund refund, string? channel, DateTimeOffset now)
    {
        Receipt receipt = new()
        {
            Id = ReceiptId.New(),
            Order = order,
            Kind = ReceiptKind.Refund,
            RefundId = refund.Id,
            Amount = refund.Amount,
            Currency = refund.Currency,
            State = ReceiptState.Pending,
            DueAt = now
        };
        receipt._payments.Add(new ReceiptPayment(refund.Reference, refund.Amount, channel));
        return receipt;
    }

    internal void Issue(FiscalRecord record, DateTimeOffset now)
    {
        End(ReceiptState.Issued, now);
        FiscalReference = record.Reference;
        IssuedAt = record.IssuedAt;
        VerificationUrl = record.VerificationUrl;
        VerificationCode = record.VerificationCode;
    }

    internal void Refuse(string reason, DateTimeOffset now)
    {
        End(ReceiptState.Refused, now);
        RefusalReason = reason;
    }

    internal void Abandon(DateTimeOffset now) => End(ReceiptState.Abandoned, now);

    private void End(ReceiptState state, DateTimeOffset now)
    {
        if (State is not ReceiptState.Pending)
            throw new DomainException($"Receipt {Id} is {State} and cannot become {state}.");

        State = state;
        EndedAt = now;
    }
}
