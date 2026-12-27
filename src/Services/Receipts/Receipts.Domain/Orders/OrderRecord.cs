using Common.Domain;
using Receipts.Domain.Documents;
using Receipts.Domain.Documents.Events;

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

    /// <summary>Whose order it is, for their own read of its receipts (ADR-366).</summary>
    /// <remarks>Null until a packing names one, and the empty id once they are erased (§11.7).</remarks>
    public Guid? CustomerId { get; private set; }

    /// <summary>The erasure requests the customer was already under when the order was placed (ADR-099).</summary>
    public IReadOnlyList<Guid> ErasedUnder { get; private set; } = [];

    /// <summary>The supplements the order was paid by beside its first payment, each of which the sale waits for
    /// (ADR-411); null until a packing names them, which one from an older publisher does not.</summary>
    public IReadOnlyList<int>? SupplementSequences { get; private set; }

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

    /// <summary>When an event last added to this record, by this service's clock: what its retention counts from.
    /// </summary>
    public DateTimeOffset LastEventAt { get; private set; }

    public IReadOnlyList<PackedLine> Lines => _lines.AsReadOnly();
    public IReadOnlyList<PackedCharge> Charges => _charges.AsReadOnly();
    public IReadOnlyList<Capture> Captures => _captures.AsReadOnly();
    public IReadOnlyList<Refund> Refunds => _refunds.AsReadOnly();

    private OrderRecord() { }

    public OrderRecord(OrderId id) => Id = id;

    /// <summary>Takes the order's final content; no amendment follows a packing (ADR-314, ADR-319).</summary>
    /// <param name="customerId">Null from a publisher of before it was stated (ADR-366).</param>
    /// <param name="supplementSequences">Null from a publisher of before they were stated (ADR-411).</param>
    public IReadOnlyList<Receipt> Pack(
        PackedContent content,
        DateTimeOffset packedAt,
        DateTimeOffset now,
        Guid? customerId = null,
        IReadOnlyList<Guid>? erasedUnder = null,
        IReadOnlyList<int>? supplementSequences = null)
    {
        if (PackedAt is not null)
            return [];

        LastEventAt = now;
        PackedAt = packedAt;
        CustomerId = customerId;
        ErasedUnder = [.. erasedUnder ?? []];
        SupplementSequences = supplementSequences?.ToList();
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
    public void Cancel(DateTimeOffset cancelledAt, DateTimeOffset now)
    {
        if (CancelledAt is not null)
            return;

        LastEventAt = now;
        CancelledAt = cancelledAt;
    }

    public IReadOnlyList<Receipt> Take(Capture capture, DateTimeOffset now)
    {
        if (_captures.Exists(c => c.Reference == capture.Reference))
            return [];

        LastEventAt = now;
        _captures.Add(capture);
        return TakeDue(now);
    }

    public IReadOnlyList<Receipt> Return(Refund refund, DateTimeOffset now)
    {
        if (_refunds.Exists(r => r.Id == refund.Id))
            return [];

        LastEventAt = now;
        _refunds.Add(refund);
        return TakeDue(now);
    }

    /// <summary>The fiscal channel issued one of this order's receipts (ADR-357).</summary>
    public void Issue(Receipt receipt, FiscalRecord record, DateTimeOffset now)
    {
        receipt.Issue(record, now);
        Raise(new ReceiptIssuedDomainEvent(Id, receipt.Id, receipt.Kind, now));
    }

    /// <summary>The fiscal channel, or this service, refused one as it is (ADR-363).</summary>
    public void Refuse(Receipt receipt, string reason, DateTimeOffset now)
    {
        receipt.Refuse(reason, now);
        Raise(new ReceiptFailedDomainEvent(Id, receipt.Id, receipt.Kind, receipt.State, now));
    }

    /// <summary>The fiscal channel was asked for one for as long as this service asks (ADR-357).</summary>
    public void Abandon(Receipt receipt, DateTimeOffset now)
    {
        receipt.Abandon(now);
        Raise(new ReceiptFailedDomainEvent(Id, receipt.Id, receipt.Kind, receipt.State, now));
    }

    /// <summary>What a receipt states: every line that was packed and every charge, or null for a refund of less than
    /// the sale (ADR-357).</summary>
    public PackedContent? StatedOn(Receipt receipt) =>
        receipt.Kind is ReceiptKind.Sale || (receipt.Amount == Total && receipt.Currency == Currency)
            ? new PackedContent(
                Currency!,
                Total!.Value,
                Subtotal,
                DiscountTotal,
                ChargesTotal,
                TaxTotal,
                PricesIncludeTax,
                [.. _lines.Where(l => l.Quantity > 0m)],
                Charges)
            : null;

    /// <summary>The lines a refund of less than the sale gives back for, or none where it is by amount.</summary>
    /// <returns>Null where the refund names a line, or more of one, that was not packed (ADR-363).</returns>
    public IReadOnlyList<ReturnedLine>? ReturnedOn(Receipt receipt)
    {
        if (receipt.RefundId is not { } id || StatedOn(receipt) is not null)
            return [];

        List<ReturnedLine> returned = [];
        foreach (RefundLine named in _refunds.Single(r => r.Id == id).Lines)
        {
            PackedLine? packed = _lines.Find(l => l.LineId == named.LineId && l.Quantity >= named.Quantity);
            if (packed is null)
                return null;

            returned.Add(new ReturnedLine(packed, named.Quantity, named.Amount));
        }

        return returned;
    }

    private List<Receipt> TakeDue(DateTimeOffset now)
    {
        List<Receipt> due = [];

        if (SaleDueAt is null)
        {
            if (InsideTheSale() is not { } inside)
                return due;

            SaleDueAt = now;
            due.Add(Receipt.ForSale(Id, Total!.Value, Currency!, Kept(inside), now));
            inside.ForEach(r => r.Settle());
        }

        // Of a payment that came after the sale receipt, which never counted what went straight back (ADR-399).
        ReturnedAtOnce().ForEach(r => r.Settle());

        foreach (Refund refund in Outstanding())
        {
            refund.Settle();
            due.Add(Receipt.ForRefund(Id, refund, ChannelOf(refund), now));
        }

        return due;
    }

    /// <summary>The refunds the sale receipt nets off, once the order is packed, not cancelled and its total is kept
    /// (ADR-354); null until then.</summary>
    /// <remarks>What a payment said goes back at once is waited for (ADR-399), and so is each payment the packing named
    /// (ADR-411).</remarks>
    private List<Refund>? InsideTheSale()
    {
        if (PackedAt is null || CancelledAt is not null || Total is not > 0m || _captures.Count == 0 ||
            _captures.Exists(c => c.Currency != Currency) || LacksACapture())
        {
            return null;
        }

        decimal taken = _captures.Sum(c => c.Amount);
        List<Refund> atOnce = ReturnedAtOnce();
        if (atOnce.Count == _captures.Count(c => c.Returning > 0m) && taken - atOnce.Sum(r => r.Amount) == Total)
            return atOnce;

        List<Refund> all = Outstanding();
        bool covered = _captures.TrueForAll(
            c => all.Where(r => r.Reference == c.Reference).Sum(r => r.Amount) >= c.Returning);
        return covered && taken - all.Sum(r => r.Amount) == Total ? all : null;
    }

    /// <summary>Whether a payment the packing named has not been captured, as far as this record knows.</summary>
    /// <remarks>A capture kept without its sequence may be any of them, so each stands in for one (ADR-411).</remarks>
    private bool LacksACapture() =>
        SupplementSequences is not null &&
        SupplementSequences.Prepend(0).Count(s => !_captures.Exists(c => c.Sequence == s)) >
        _captures.Count(c => c.Sequence is null);

    /// <summary>The refund of each payment that said some of it goes back at once, where it came and no receipt has
    /// counted that much of the payment.</summary>
    private List<Refund> ReturnedAtOnce() =>
    [
        .. _captures
            .Where(c =>
                c.Returning > 0m &&
                _refunds.Where(r => r.Settled && r.Reference == c.Reference).Sum(r => r.Amount) < c.Returning)
            .Select(c => _refunds.Find(r =>
                !r.Settled && r.Reference == c.Reference && r.Amount == c.Returning && r.Lines.Count == 0))
            .OfType<Refund>()
    ];

    /// <summary>What each payment took for the sale, less what a refund inside it gave back.</summary>
    private List<ReceiptPayment> Kept(List<Refund> inside) =>
    [
        .. _captures
            .Select(c => new ReceiptPayment(
                c.Reference,
                c.Amount - inside.Where(r => r.Reference == c.Reference).Sum(r => r.Amount),
                c.Channel))
            .Where(p => p.Amount > 0m)
    ];

    // One payment has one channel, so where the refund's event stated none its capture's may.
    private string? ChannelOf(Refund refund) =>
        refund.Channel ?? _captures.Find(c => c.Reference == refund.Reference)?.Channel;

    /// <summary>The refunds no receipt has counted, of captured money alone: a released hold took none.</summary>
    private List<Refund> Outstanding() =>
        [.. _refunds.Where(r => !r.Settled && _captures.Exists(c => c.Reference == r.Reference))];
}
