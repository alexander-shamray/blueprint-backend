using Common.Domain;
using Receipts.Domain.Documents;

namespace Receipts.Domain.Orders;

/// <summary>Receipts' own copy of an order: what was packed, what was paid, and which receipts that made due.</summary>
/// <remarks>
/// Four events fill it and nothing orders them (§9.4), so each is recorded whenever it comes and the question of what
/// is due is asked again after it. One that arrives twice changes nothing.
/// </remarks>
public sealed class OrderRecord : AggregateRoot<OrderId>
{
    private readonly List<PackedLine> _lines = [];
    private readonly List<PackedCharge> _charges = [];
    private readonly List<Capture> _captures = [];
    private readonly List<Refund> _refunds = [];

    public DateTimeOffset? PackedAt { get; private set; }
    public string? Currency { get; private set; }
    public decimal? Total { get; private set; }
    public decimal? Subtotal { get; private set; }
    public decimal? DiscountTotal { get; private set; }
    public decimal? ChargesTotal { get; private set; }
    public decimal? TaxTotal { get; private set; }
    public bool? PricesIncludeTax { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>When the order's one sale receipt came due; null until it does.</summary>
    public DateTimeOffset? SaleDueAt { get; private set; }

    public IReadOnlyList<PackedLine> Lines => _lines.AsReadOnly();
    public IReadOnlyList<PackedCharge> Charges => _charges.AsReadOnly();
    public IReadOnlyList<Capture> Captures => _captures.AsReadOnly();
    public IReadOnlyList<Refund> Refunds => _refunds.AsReadOnly();

    private OrderRecord() { }

    public OrderRecord(OrderId id) => Id = id;

    /// <summary>Takes the order's final content; no amendment follows a packing (ADR-314, ADR-319).</summary>
    public IReadOnlyList<Receipt> Pack(PackedContent content, DateTimeOffset packedAt, DateTimeOffset now)
    {
        if (PackedAt is not null)
            return [];

        PackedAt = packedAt;
        Currency = content.Currency;
        Total = content.Total;
        Subtotal = content.Subtotal;
        DiscountTotal = content.DiscountTotal;
        ChargesTotal = content.ChargesTotal;
        TaxTotal = content.TaxTotal;
        PricesIncludeTax = content.PricesIncludeTax;
        _lines.AddRange(content.Lines);
        _charges.AddRange(content.Charges);
        return TakeDue(now);
    }

    /// <summary>Ends the sale if its receipt is not due yet: money taken for a cancelled order is no sale.</summary>
    public void Cancel(DateTimeOffset cancelledAt) => CancelledAt ??= cancelledAt;

    public IReadOnlyList<Receipt> Take(Capture capture, DateTimeOffset now)
    {
        if (_captures.Exists(c => c.Reference == capture.Reference))
            return [];

        _captures.Add(capture);
        return TakeDue(now);
    }

    public IReadOnlyList<Receipt> Return(Refund refund, DateTimeOffset now)
    {
        if (_refunds.Exists(r => r.Id == refund.Id))
            return [];

        _refunds.Add(refund);
        return TakeDue(now);
    }

    private List<Receipt> TakeDue(DateTimeOffset now)
    {
        List<Receipt> due = [];

        if (SaleDueAt is null)
        {
            if (!SaleStands(out bool netted))
                return due;

            SaleDueAt = now;
            due.Add(Receipt.ForSale(Id, Total!.Value, Currency!, now));

            if (netted)
            {
                foreach (Refund refund in Outstanding())
                    refund.Settle();
            }
        }

        foreach (Refund refund in Outstanding())
        {
            refund.Settle();
            due.Add(Receipt.ForRefund(Id, refund, now));
        }

        return due;
    }

    /// <summary>The order is packed and not cancelled, and what was taken for it is its total (ADR-354).</summary>
    /// <param name="netted">The refunds so far are what brought a larger sum down to the total.</param>
    private bool SaleStands(out bool netted)
    {
        netted = false;

        if (PackedAt is null || CancelledAt is not null || Total is not > 0m || _captures.Count == 0 ||
            _captures.Exists(c => c.Currency != Currency))
        {
            return false;
        }

        decimal taken = _captures.Sum(c => c.Amount);
        if (taken == Total)
            return true;

        netted = taken - Outstanding().Sum(r => r.Amount) == Total;
        return netted;
    }

    /// <summary>The refunds no receipt has counted, of captured money alone: a released hold took none.</summary>
    private List<Refund> Outstanding() =>
        [.. _refunds.Where(r => !r.Settled && _captures.Exists(c => c.Reference == r.Reference))];
}
