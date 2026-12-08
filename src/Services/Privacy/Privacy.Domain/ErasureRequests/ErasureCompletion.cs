namespace Privacy.Domain.ErasureRequests;

/// <summary>One holder's answer to a request: how many records it erased, and whether the answer counts.</summary>
/// <remarks>Counted only when the holder is in the set stored on the request and keeps nothing past what the request
/// admits; others are kept to be seen (ADR-092, ADR-276).</remarks>
public sealed class ErasureCompletion
{
    public string Responder { get; private set; } = "";

    /// <summary>The most records this holder reported removing in any pass.</summary>
    public int Count { get; private set; }

    public bool Counted { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    /// <summary>When the last record the law has this holder keep goes, or null when it keeps none
    /// (ADR-276).</summary>
    public DateTimeOffset? RetainedUntil { get; private set; }

    // EF Core materialisation only (§5.4).
    private ErasureCompletion() { }

    internal ErasureCompletion(
        string responder,
        int count,
        bool counted,
        DateTimeOffset receivedAt,
        DateTimeOffset? retainedUntil)
    {
        Responder = responder;
        Count = count;
        Counted = counted;
        ReceivedAt = receivedAt;
        RetainedUntil = retainedUntil;
    }

    /// <summary>An amended set decides afresh whether this holder's answer counts.</summary>
    internal void Recount(bool counted) => Counted = counted;

    /// <summary>A reissue erases again and reports again; the record keeps the most it ever removed, and the newest
    /// word on what the holder still keeps.</summary>
    internal void Repeat(int count, bool counted, DateTimeOffset receivedAt, DateTimeOffset? retainedUntil)
    {
        Count = Math.Max(Count, count);
        Counted = counted;
        ReceivedAt = receivedAt;
        RetainedUntil = retainedUntil;
    }
}
