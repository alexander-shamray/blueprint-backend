using Common.Domain;

namespace Exchange.Domain.Flows;

/// <summary>How far one flow has been read, and what it reads next (ADR-368).</summary>
public sealed class ImportFlow : AggregateRoot<FlowKey>
{
    /// <summary>The protocol's own width for a cursor.</summary>
    public const int MaxCursorLength = 512;

    private ImportFlow()
    {
    }

    public ImportFlow(FlowKey id, FlowKind kind, Guid? locationId = null)
    {
        if (kind is FlowKind.Stock != locationId.HasValue)
            throw new DomainException("A stock flow names its location, and no other flow has one.");

        Id = id;
        Kind = kind;
        LocationId = locationId;
    }

    public FlowKind Kind { get; private set; }

    public Guid? LocationId { get; private set; }

    /// <summary>The connector's own, given back as it is; null until a page has been handed over.</summary>
    public string? Cursor { get; private set; }

    /// <summary>Whether the read under way has another page.</summary>
    public bool More { get; private set; }

    /// <summary>Whether the read under way is of everything.</summary>
    public bool Full { get; private set; }

    /// <summary>The stock read under way, whose every page states it.</summary>
    public Guid? ReadId { get; private set; }

    /// <summary>When the last read of either kind ended.</summary>
    public DateTimeOffset? LastReadAt { get; private set; }

    /// <summary>When the flow was first tried, whatever came of it: the age of one that has never been read to its end
    /// counts from here, since each first page moves <see cref="FullStartedAt"/>.</summary>
    /// <remarks>Products or prices tried again after a silence past <see cref="FlowPace.StaleAfter"/>, before any page,
    /// start over: the connector may have stopped offering them.</remarks>
    public DateTimeOffset? FirstTriedAt { get; private set; }

    /// <summary>When the read of everything under way began.</summary>
    public DateTimeOffset? FullStartedAt { get; private set; }

    /// <summary>When the last read of everything that ended had begun.</summary>
    public DateTimeOffset? LastFullAt { get; private set; }

    /// <summary>When a read of everything was asked for that has not begun.</summary>
    public DateTimeOffset? FullRequestedAt { get; private set; }

    /// <summary>When the first of the tries that have failed since the last page was made.</summary>
    public DateTimeOffset? FailingSince { get; private set; }

    public DateTimeOffset? LastFailedAt { get; private set; }

    /// <summary>The page to ask for now, or null where none is due.</summary>
    /// <param name="unconfirmed">Whether Inventory holds no confirmed figure of the location, whatever this flow has
    /// read before: its stock source was changed and changed back.</param>
    public FlowRead? NextRead(DateTimeOffset now, FlowPace pace, bool unconfirmed = false)
    {
        if (LastFailedAt is { } failed && now < failed + FlowPace.RetryDelay)
            return null;

        // A read under way goes on to its end, but one of changes confirms no location that has lost its figures.
        // The start of one of changes is not kept, so the end of the read before it stands for it.
        if (More && (Full || !unconfirmed))
        {
            DateTimeOffset? began = Full ? FullStartedAt : LastReadAt;

            return new FlowRead(Cursor, Full, ReadId, now, began ?? DateTimeOffset.MinValue);
        }

        if (unconfirmed || FullRequestedAt is not null || LastFullAt is not { } full || full < pace.LastFullDue(now))
            return new FlowRead(null, Full: true, ReadId: null, now, now);

        return LastReadAt is { } last && now < last + pace.Interval
            ? null
            : new FlowRead(Cursor, Full: false, ReadId: null, now, now);
    }

    /// <summary>Records a page that was handed over and answered, refusals included.</summary>
    public void Took(FlowRead read, string next, bool more, Guid? readId, DateTimeOffset now, FlowPace pace)
    {
        Tried(read.At, pace);

        if (read.After is null)
        {
            FullStartedAt = read.At;

            // One asked for after this read began is not answered by it.
            if (FullRequestedAt <= read.At)
                FullRequestedAt = null;
        }

        if (FailingSince is { } since && now - since >= pace.AfterOutage && !read.Full)
            FullRequestedAt ??= now;

        FailingSince = null;
        LastFailedAt = null;
        Cursor = next;
        More = more;
        Full = more && read.Full;
        ReadId = more ? readId : null;

        if (more)
            return;

        LastReadAt = now;
        if (read.Full)
            LastFullAt = FullStartedAt;
    }

    /// <summary>Records a try that moved nothing.</summary>
    /// <param name="cursorLost">Whether the connector no longer holds the read or the cursor, so that everything is
    /// read again from none.</param>
    public void Failed(DateTimeOffset now, FlowPace pace, bool cursorLost = false)
    {
        Tried(now, pace);
        FailingSince ??= now;
        LastFailedAt = now;

        if (!cursorLost)
            return;

        Cursor = null;
        More = false;
        Full = false;
        ReadId = null;
        FullRequestedAt ??= now;
    }

    private void Tried(DateTimeOffset at, FlowPace pace)
    {
        bool silent = Kind is not FlowKind.Stock && FullStartedAt is null && at - LastFailedAt > pace.StaleAfter;
        if (silent || FirstTriedAt is null)
            FirstTriedAt = at;
    }
}
