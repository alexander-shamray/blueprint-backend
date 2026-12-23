using Common.Domain;

namespace Exchange.Domain.Sales;

/// <summary>What this service keeps of an order to tell its sale to the source: the packing, what became of it, and a
/// document for each location the source counts (ADR-370).</summary>
/// <remarks>Three events fill it and nothing orders them (§9.4); one that comes twice changes nothing.</remarks>
public sealed class SaleOrder : AggregateRoot<OrderId>
{
    private readonly List<SaleDocument> _documents = [];

    private SaleOrder()
    {
    }

    public SaleOrder(OrderId id) => Id = id;

    public DateTimeOffset? PackedAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>What was packed; null before that, and once the documents say it.</summary>
    public PackedSale? Packed { get; private set; }

    /// <summary>Whether the order is packed and its documents are not written yet.</summary>
    public bool AwaitsDocuments { get; private set; }

    public IReadOnlyList<SaleDocument> Documents => _documents.AsReadOnly();

    /// <summary>Takes the order's final content; one cancelled already has no sale to tell.</summary>
    public void Pack(PackedSale sale)
    {
        if (PackedAt is not null)
            return;

        PackedAt = sale.PackedAt;
        if (CancelledAt is not null)
            return;

        Packed = sale;
        AwaitsDocuments = true;
    }

    public void Deliver(DateTimeOffset occurredAt)
    {
        DeliveredAt ??= occurredAt;
        OweStatuses();
    }

    public void Cancel(DateTimeOffset occurredAt, DateTimeOffset now)
    {
        if (CancelledAt is not null)
            return;

        CancelledAt = occurredAt;
        Forget();

        foreach (SaleDocument refused in _documents.Where(document => document.State is DocumentState.Refused))
            refused.Close(now);
        OweStatuses();
    }

    /// <summary>The locations among <paramref name="counted"/> something was packed from, in one order for every
    /// writer, since each location's number is held to the end of the unit.</summary>
    public IReadOnlyList<Guid> FilledFrom(IReadOnlySet<Guid> counted) =>
    [
        .. (Packed?.Lines ?? [])
            .Where(line => line is { Quantity: > 0, LocationId: { } at } && counted.Contains(at))
            .Select(line => line.LocationId!.Value)
            .Distinct()
            .Order()
    ];

    /// <summary>Writes one document for each location a number was taken at, the first with the charges.</summary>
    public void Write(
        IReadOnlyList<(Guid LocationId, long Number)> numbers,
        IReadOnlyDictionary<Guid, string> externalIds,
        DateTimeOffset now)
    {
        if (Packed is not { } sale)
            throw new DomainException($"Order {Id} has no packing to write documents of.");

        foreach ((Guid location, long number) in numbers)
        {
            DocumentContent content = DocumentContent.Of(
                sale,
                sale.Lines.Where(line => line.LocationId == location && line.Quantity > 0),
                externalIds,
                withCharges: _documents.Count == 0);
            _documents.Add(new SaleDocument(Id, location, number, content, now));
        }

        Forget();
    }

    /// <summary>Records what the source said of a document, null where it took it.</summary>
    public void Answered(DocumentId id, SaleRefusal? refusal, DateTimeOffset now)
    {
        SaleDocument document = Get(id);
        if (document.State is not DocumentState.Queued)
            throw new DomainException($"Document {id} is {document.State} and awaits no answer.");

        document.Answered(refusal);

        // Its goods were given back, so there is nothing for a person to post.
        if (document.State is DocumentState.Refused && CancelledAt is not null)
            document.Close(now);
        OweStatuses();
    }

    /// <summary>Records what the source said of the status that happened at <paramref name="occurredAt"/>.</summary>
    public void StatusAnswered(DocumentId id, DateTimeOffset occurredAt, SaleRefusal? refusal)
    {
        Get(id).StatusAnswered(occurredAt, refusal);
        OweStatuses();
    }

    /// <summary>Sends a refused document again, as a new one under <paramref name="number"/>.</summary>
    public SaleDocument Resend(
        DocumentId id,
        long number,
        IReadOnlyDictionary<Guid, string> externalIds,
        DateTimeOffset now)
    {
        SaleDocument refused = Get(id);
        if (refused.State is not DocumentState.Refused)
            throw new DomainException($"Document {id} is {refused.State}, and only a refused one is sent again.");

        SaleDocument again = new(Id, refused.LocationId, number, refused.Content.Renamed(externalIds), now);
        refused.Replace(again.Id);
        _documents.Add(again);

        return again;
    }

    /// <summary>A person dealt with the refusal at the source, of the document or of a status it was sent.</summary>
    /// <returns>Whether there is, or was, a refusal that a person can close.</returns>
    public bool Close(DocumentId id, DateTimeOffset now)
    {
        SaleDocument document = Get(id);
        switch (document.State)
        {
            case DocumentState.Refused:
                document.Close(now);
                return true;
            case DocumentState.Accepted:
                document.ForgetStatusRefusal();
                return true;
            default:
                return document.State is DocumentState.Closed;
        }
    }

    public SaleDocument Get(DocumentId id) =>
        _documents.Find(document => document.Id == id) ??
            throw new DomainException($"Order {Id} has no document {id}.");

    private void Forget()
    {
        Packed = null;
        AwaitsDocuments = false;
    }

    private void OweStatuses()
    {
        foreach (SaleDocument document in _documents)
        {
            (SaleStatus Status, DateTimeOffset At)? next = document.State is DocumentState.Accepted
                ? Next(document.StatusThrough)
                : null;
            document.Owe(next?.Status, next?.At);
        }
    }

    private (SaleStatus Status, DateTimeOffset At)? Next(DateTimeOffset? after)
    {
        List<(SaleStatus Status, DateTimeOffset At)> owed = [];
        if (DeliveredAt is { } delivered && !(delivered <= after))
            owed.Add((SaleStatus.Delivered, delivered));
        if (CancelledAt is { } cancelled && !(cancelled <= after))
            owed.Add((SaleStatus.Cancelled, cancelled));

        return owed.Count == 0 ? null : owed.MinBy(status => status.At);
    }
}
