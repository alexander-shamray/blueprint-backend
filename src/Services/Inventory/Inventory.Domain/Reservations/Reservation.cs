using Common.Domain;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations.Events;
using Inventory.Domain.Stock;
using Inventory.Domain.Stock.Events;

namespace Inventory.Domain.Reservations;

/// <summary>One row per order (§3.2); the stock counters move underneath it by §7.3's statement.</summary>
/// <remarks>A <see cref="ReservationStatus.Released"/> row with no lines is ADR-024's tombstone.</remarks>
public sealed class Reservation : AggregateRoot<OrderId>
{
    private readonly List<ReservationLine> _lines = [];
    private readonly List<ProductId> _unavailable = [];
    private readonly List<ReservationShortfall> _shortfalls = [];

    public ReservationStatus Status { get; private set; }

    /// <summary>The last order revision applied; zero until an amendment moves the lines (ADR-320).</summary>
    public int Revision { get; private set; }

    public IReadOnlyList<ReservationShortfall> Shortfalls => _shortfalls.AsReadOnly();
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public IReadOnlyList<ReservationLine> Lines => _lines.AsReadOnly();

    /// <summary>The lines the ledger may still move: a settled one's sale is in its figures (ADR-332).</summary>
    public IReadOnlyList<ReservationLine> OpenLines => [.. _lines.Where(l => !l.Settled)];

    public IReadOnlyList<ProductId> UnavailableProductIds => _unavailable.AsReadOnly();
    public DateTimeOffset? DespatchedUnreservedAt { get; private set; }

    private Reservation() { }

    private Reservation(OrderId id, ReservationStatus status, IEnumerable<ReservationLine> lines, DateTimeOffset now)
    {
        Id = id;
        Status = status;
        CreatedAt = now;
        UpdatedAt = now;
        _lines.AddRange(lines);
    }

    public static Reservation Reserve(
        OrderId order,
        IReadOnlyList<ReservationLine> lines,
        IReadOnlyList<ReservedLevel> levels,
        DateTimeOffset now)
    {
        CheckLines(lines);
        CheckHeld(lines);
        var reservation = new Reservation(order, ReservationStatus.Reserved, lines, now);
        reservation.Raise(new StockReservedDomainEvent(order, [.. lines], now));
        reservation.RaiseLevels(levels);
        return reservation;
    }

    public static Reservation Fail(
        OrderId order,
        IReadOnlyList<ReservationLine> lines,
        IReadOnlyList<ProductId> unavailable,
        DateTimeOffset now)
    {
        CheckLines(lines);
        var reservation = new Reservation(order, ReservationStatus.Failed, lines, now);
        reservation._unavailable.AddRange(unavailable);
        reservation.Raise(new StockReservationFailedDomainEvent(order, unavailable, now));
        return reservation;
    }

    public static Reservation Tombstone(OrderId order, DateTimeOffset now)
    {
        var reservation = new Reservation(order, ReservationStatus.Released, [], now);
        reservation.Raise(new StockReleasedDomainEvent(order, now));
        return reservation;
    }

    internal static Reservation Rehydrate(
        OrderId order,
        ReservationStatus status,
        IReadOnlyList<ReservationLine> lines,
        IReadOnlyList<ProductId>? unavailable = null)
    {
        var reservation = new Reservation(order, status, lines, DateTimeOffset.MinValue);
        reservation._unavailable.AddRange(unavailable ?? []);
        return reservation;
    }

    /// <summary>ADR-024's first guarantee: every call raises the postcondition.</summary>
    public void Release(IReadOnlyList<ReservedLevel> levels, DateTimeOffset now)
    {
        if (Status == ReservationStatus.Reserved)
        {
            Status = ReservationStatus.Released;
            UpdatedAt = now;
            RaiseLevels(levels);
        }

        Raise(new StockReleasedDomainEvent(Id, now));
    }

    /// <summary>The runbook's reinstatement: an operator's act, so no <c>StockReserved</c>.</summary>
    public void Reinstate(IReadOnlyList<ReservedLevel> levels, DateTimeOffset now)
    {
        if (Status != ReservationStatus.Released || _lines.Count == 0 || DespatchedUnreservedAt is not null)
        {
            throw new DomainException(
                "Only a released reservation with lines, not yet despatched, can be reinstated.");
        }

        Status = ReservationStatus.Reserved;
        UpdatedAt = now;
        RaiseLevels(levels);
    }

    /// <summary>Reaches <see cref="ReservationStatus.Fulfilled"/>; no §3.2 event describes despatch.</summary>
    /// <param name="settled">The lines whose commitment the despatch ended, those at a local location.</param>
    public void Fulfil(IReadOnlyList<ReservationLine> settled, DateTimeOffset now)
    {
        if (Status == ReservationStatus.Fulfilled)
            return;
        if (Status != ReservationStatus.Reserved)
            throw new DomainException("Only a held reservation can be fulfilled.");

        foreach (ReservationLine line in settled)
        {
            int at = _lines.FindIndex(l => l.ProductId == line.ProductId);
            _lines[at] = _lines[at] with { Settled = true };
        }

        Status = ReservationStatus.Fulfilled;
        UpdatedAt = now;
    }

    /// <summary>ADR-029's open case: a despatch against a row already released, recorded as state.</summary>
    public void RecordDespatchUnreserved(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Released || _lines.Count == 0)
            throw new DomainException("Only a released reservation with lines can record an unreserved despatch.");
        if (DespatchedUnreservedAt is not null)
            return;

        DespatchedUnreservedAt = now;
        UpdatedAt = now;
        Raise(new DespatchedUnreservedDomainEvent(Id, now));
    }

    /// <summary>Only a held reservation moves, and only to a revision it has not passed (ADR-320).</summary>
    public bool Admits(int revision) => Status == ReservationStatus.Reserved && revision > Revision;

    /// <summary>
    /// What an amendment asks of the ledger: each product it names at its quantity, at the location named for it, else
    /// where its line is; a product with no line, above zero, at the location named, else where the lowest product is;
    /// an unnamed line keeps its quantity (ADR-320, ADR-358, ADR-380).
    /// </summary>
    public IReadOnlyList<ReservationLine> Wanted(IReadOnlyList<ReservationLine> amended)
    {
        if (Status != ReservationStatus.Reserved)
            throw new DomainException("Only a held reservation is amended.");

        ReservationLine home = _lines.OrderBy(l => l.ProductId.Value).First();
        Dictionary<ProductId, ReservationLine> named = amended.ToDictionary(l => l.ProductId);

        List<ReservationLine> wanted =
        [
            .. _lines.Select(l => named.TryGetValue(l.ProductId, out ReservationLine? to) ? Moved(l, to) : l)
        ];
        // A new product at nothing holds nothing, and a line with no stock row there could be neither fulfilled nor
        // given back.
        wanted.AddRange(
            amended
                .Where(l => l.Quantity > 0 && _lines.All(held => held.ProductId != l.ProductId))
                .Select(l => l.LocationId is { } at
                    ? Taken(l, at)
                    : new ReservationLine(l.ProductId, l.Quantity, home.LocationId, home.Settled)));
        return wanted;
    }

    private ReservationLine Moved(ReservationLine held, ReservationLine to)
    {
        if (to is not { Quantity: > 0, LocationId: { } at } || at == held.LocationId)
            return held with { Quantity = to.Quantity };

        // Goods whose sale a location's figures count are neither given back nor taken there again (ADR-332).
        return held.Quantity > 0 && (held.Settled || SettledAt(at))
            ? held with { Quantity = to.Quantity }
            : Taken(to, at);
    }

    // Where the order's sale is settled the new product's is too: one read settles the order there (ADR-332).
    private ReservationLine Taken(ReservationLine line, LocationId at) =>
        new(line.ProductId, line.Quantity, at, SettledAt(at));

    private bool SettledAt(LocationId at) => _lines.Any(l => l.LocationId == at && l.Settled);

    /// <summary>
    /// Holds what the ledger moved to; a line it could not cover in full is recorded as a shortfall and does not
    /// refuse the amendment, since the goods have already been packed (ADR-320).
    /// </summary>
    /// <param name="asked">The amendment's lines, so that one held elsewhere than it names is said to be (ADR-380).
    /// </param>
    public void Amend(
        int revision,
        IReadOnlyList<ReservationLine> held,
        IReadOnlyList<ReservationLine> shortfalls,
        IReadOnlyList<ReservedLevel> levels,
        DateTimeOffset now,
        IReadOnlyList<ReservationLine>? asked = null)
    {
        if (!Admits(revision))
            throw new DomainException("Only a held reservation moves, and only to a later revision.");

        CheckAmended(held);
        if (shortfalls.Any(l => l.Quantity <= 0))
            throw new DomainException("A shortfall is above zero.");

        // A line the move left as it was keeps its tracked instance, so only a changed line is written.
        foreach (ReservationLine line in held)
        {
            int at = _lines.FindIndex(l => l.ProductId == line.ProductId);
            if (at < 0)
                _lines.Add(line);
            else if (_lines[at] != line)
                _lines[at] = line;
        }

        _shortfalls.AddRange(shortfalls.Select(l => new ReservationShortfall(revision, l.ProductId, l.Quantity)));
        Revision = revision;
        UpdatedAt = now;
        RaiseLevels(levels);

        if (shortfalls.Count > 0)
            Raise(new AmendmentShortfallDomainEvent(Id, revision, now));

        UnmovedLine[] unmoved =
        [
            .. from line in asked ?? []
               join at in _lines on line.ProductId equals at.ProductId
               where line is { Quantity: > 0, LocationId: not null } && line.LocationId != at.LocationId
               select new UnmovedLine(line.ProductId, line.LocationId!.Value, at.LocationId!.Value)
        ];
        if (unmoved.Length > 0)
            Raise(new StockMoveFailedDomainEvent(Id, revision, unmoved, now));
    }

    /// <summary>A command that arrives again is answered again rather than ignored (ADR-024).</summary>
    public void AnswerAgain(DateTimeOffset now)
    {
        switch (Status)
        {
            case ReservationStatus.Reserved:
            case ReservationStatus.Fulfilled:
                // The lines as they are held now, an amendment's included: the answer is about this row (ADR-328).
                Raise(new StockReservedDomainEvent(Id, [.. _lines], now));
                break;
            case ReservationStatus.Failed:
                Raise(new StockReservationFailedDomainEvent(Id, UnavailableProductIds, now));
                break;
            case ReservationStatus.Released:
                Raise(new StockReleasedDomainEvent(Id, now));
                break;
            default:
                throw new DomainException($"No answer is defined for {Status}.");
        }
    }

    private void RaiseLevels(IReadOnlyList<ReservedLevel> levels)
    {
        // No clock: a product's events are ordered against the row the ledger stamped (§7.3).
        foreach (ReservedLevel level in levels)
        {
            Raise(
                new StockLevelChangedDomainEvent(
                    level.ProductId,
                    level.Available,
                    level.LocationId,
                    level.LocationAvailable,
                    level.UpdatedAt));
        }
    }

    // A held line is given back and fulfilled at its location, so one with none could be neither (ADR-318).
    private static void CheckHeld(IReadOnlyList<ReservationLine> lines)
    {
        if (lines.Any(l => l.LocationId is null))
            throw new DomainException("A reserved line is held at a location.");
    }

    private static void CheckLines(IReadOnlyList<ReservationLine> lines)
    {
        CheckShape(lines);
        if (lines.Any(l => l.Quantity <= 0))
            throw new DomainException("A line's quantity must be positive.");
    }

    // Zero is allowed here: the line stays on the order at nothing, and a later revision may raise it (ADR-320).
    private static void CheckAmended(IReadOnlyList<ReservationLine> lines)
    {
        CheckShape(lines);
        CheckHeld(lines);
        if (lines.Any(l => l.Quantity < 0))
            throw new DomainException("A line's quantity is zero or more.");
    }

    private static void CheckShape(IReadOnlyList<ReservationLine> lines)
    {
        if (lines.Count == 0)
            throw new DomainException("A reservation needs at least one line.");
        if (lines.Select(l => l.ProductId).Distinct().Count() != lines.Count)
            throw new DomainException("A product appears at most once in a reservation.");
        // The column holds this many places and would round a finer one without a word (ADR-268, ADR-282).
        if (lines.Any(l => decimal.Round(l.Quantity, UnitsOfMeasure.MaxDecimalPlaces) != l.Quantity))
            throw new DomainException("A line's quantity has no more decimal places than any unit allows.");
    }
}
