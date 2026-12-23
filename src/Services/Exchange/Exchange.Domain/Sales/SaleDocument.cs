using Common.Domain;

namespace Exchange.Domain.Sales;

/// <summary>One order's sale at one location, under a number of that location's (ADR-370).</summary>
/// <remarks>An entity and no root (§6.3): its <see cref="SaleOrder"/> alone moves it, but for
/// <see cref="SettledAt"/>, which a page of figures sets on every document it counts (ADR-370).</remarks>
public sealed class SaleDocument : Entity<DocumentId>
{
    /// <summary>The protocol's largest number, the last integer every JSON reader holds exactly (ADR-367).</summary>
    public const long MaxNumber = 9_007_199_254_740_991;

    private SaleDocument()
    {
        Content = null!;
    }

    internal SaleDocument(OrderId order, Guid locationId, long number, DocumentContent content, DateTimeOffset now)
    {
        Id = DocumentId.New();
        Order = order;
        LocationId = locationId;
        Number = number;
        Content = content;
        WrittenAt = now;
        if (!content.Named)
            Refuse(new SaleRefusal(SaleRefusal.ProductUnknown, null));
    }

    public OrderId Order { get; private set; }

    public Guid LocationId { get; private set; }

    public long Number { get; private set; }

    public DocumentContent Content { get; private set; }

    public DocumentState State { get; private set; }

    public DateTimeOffset WrittenAt { get; private set; }

    /// <summary>Why the document was refused, or a status of it once it was accepted.</summary>
    public string? RefusalReason { get; private set; }

    public string? RefusalMessage { get; private set; }

    /// <summary>A figure read before this may lack what a person posted at the source.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>The document sent in place of this one.</summary>
    public DocumentId? ReplacedBy { get; private set; }

    /// <summary>When Inventory was given a figure that counts this sale.</summary>
    public DateTimeOffset? SettledAt { get; private set; }

    /// <summary>The status to send next, null while none is owed.</summary>
    public SaleStatus? NextStatus { get; private set; }

    public DateTimeOffset? NextStatusAt { get; private set; }

    /// <summary>When the last status that was answered had happened; an older one is not sent after it.</summary>
    public DateTimeOffset? StatusThrough { get; private set; }

    internal void Answered(SaleRefusal? refusal)
    {
        if (refusal is null)
            State = DocumentState.Accepted;
        else
            Refuse(refusal);
    }

    internal void StatusAnswered(DateTimeOffset occurredAt, SaleRefusal? refusal)
    {
        StatusThrough = occurredAt;
        if (refusal is not null)
            Explain(refusal);
    }

    internal void Owe(SaleStatus? status, DateTimeOffset? occurredAt)
    {
        NextStatus = status;
        NextStatusAt = occurredAt;
    }

    internal void Close(DateTimeOffset now)
    {
        State = DocumentState.Closed;
        ClosedAt = now;
    }

    internal void ForgetStatusRefusal()
    {
        RefusalReason = null;
        RefusalMessage = null;
    }

    internal void Replace(DocumentId by)
    {
        State = DocumentState.Replaced;
        ReplacedBy = by;
    }

    private void Refuse(SaleRefusal refusal)
    {
        State = DocumentState.Refused;
        Explain(refusal);
    }

    private void Explain(SaleRefusal refusal)
    {
        RefusalReason = refusal.Reason;
        RefusalMessage = refusal.Message;
    }
}
