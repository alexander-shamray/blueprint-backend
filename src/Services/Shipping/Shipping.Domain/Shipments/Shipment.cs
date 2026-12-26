using Common.Domain;
using Shipping.Domain.Shipments.Events;

namespace Shipping.Domain.Shipments;

/// <summary>§3.2's aggregate, whose moves return <c>false</c> on a superseded arrival rather than throw.</summary>
public sealed class Shipment : AggregateRoot<ShipmentId>
{
    private readonly List<TrackingEvent> _trackingEvents = [];

    public OrderId OrderId { get; private set; }

    public ShipmentStatus Status { get; private set; }

    public string? CarrierReference { get; private set; }

    public string? TrackingNumber { get; private set; }

    public string? UnfulfillableReason { get; private set; }

    public DateTimeOffset? CancellationRequestedAt { get; private set; }

    public DateTimeOffset? CancellationRefusedAt { get; private set; }

    /// <summary>The clock the address and tracking retention windows are measured from (ADR-053).</summary>
    public DateTimeOffset? TerminalAt { get; private set; }

    /// <summary>The clock ADR-052's give-up age is measured from.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The erasure requests the order's customer was already under when it was placed (ADR-099,
    /// ADR-103).</summary>
    public IReadOnlyList<Guid> ErasedUnder { get; private set; } = [];

    /// <summary>The fulfilment pass's failed passes on this row (ADR-054).</summary>
    public int Attempts { get; private set; }

    /// <summary>The tracking pass's failed passes on this row (ADR-054).</summary>
    public int PollAttempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? LockedUntil { get; private set; }

    public DateTimeOffset? NextPollAt { get; private set; }

    /// <summary>Whether a pass has taken this pending shipment, so the carrier may hold its booking.</summary>
    /// <remarks>A claim sets the lease and its backoff trades that for a count, so one of the two outlives every pass
    /// that did not finish the row, a crashed one's included (ADR-052).</remarks>
    public bool MayHoldUnansweredBooking =>
        Status == ShipmentStatus.Pending && (LockedUntil is not null || Attempts > 0);

    public IReadOnlyList<TrackingEvent> TrackingEvents => _trackingEvents.AsReadOnly();

    // EF Core materialisation only (§5.4).
    private Shipment() { }

    private Shipment(ShipmentId id, OrderId orderId, IReadOnlyList<Guid> erasedUnder, DateTimeOffset now)
    {
        Id = id;
        OrderId = orderId;
        ErasedUnder = [.. erasedUnder.Distinct()];
        Status = ShipmentStatus.Pending;
        CreatedAt = now;
        NextAttemptAt = now;
    }

    public static Shipment For(
        ShipmentId id,
        OrderId orderId,
        DateTimeOffset now,
        IReadOnlyList<Guid>? erasedUnder = null) => new(id, orderId, erasedUnder ?? [], now);

    public bool Book(string carrierReference, string trackingNumber, DateTimeOffset now)
    {
        if (Status != ShipmentStatus.Pending)
            return false;

        Require(carrierReference, ShipmentLimits.MaxCarrierReferenceLength, "the carrier's reference");
        Require(trackingNumber, ShipmentLimits.MaxTrackingNumberLength, "a tracking number");

        Status = ShipmentStatus.Booked;
        CarrierReference = carrierReference;
        TrackingNumber = trackingNumber;
        NextPollAt = now;
        return true;
    }

    /// <summary>The address owner or the carrier answered that it cannot be done.</summary>
    public bool MarkUnfulfillable(string reason, DateTimeOffset now)
    {
        if (Status != ShipmentStatus.Pending)
            return false;

        Require(reason, ShipmentLimits.MaxUnfulfillableReasonLength, "a reason");

        Status = ShipmentStatus.Unfulfillable;
        UnfulfillableReason = reason;
        TerminalAt = now;
        return true;
    }

    /// <summary>Voids a shipment no pass has taken; on any other live one it records the request.</summary>
    /// <remarks>A pending one stays claimable, so a pass repeats the booking's key and learns what the carrier holds
    /// (ADR-052); a booked one is the carrier's to decide.</remarks>
    public bool Cancel(DateTimeOffset now)
    {
        if (Status == ShipmentStatus.Pending && !MayHoldUnansweredBooking)
        {
            Status = ShipmentStatus.Voided;
            TerminalAt = now;
            return true;
        }

        if (Status is not (ShipmentStatus.Pending or ShipmentStatus.Booked) || CancellationRequestedAt is not null)
            return false;

        CancellationRequestedAt = now;
        return true;
    }

    /// <summary>Voids a pending shipment whose cancellation was requested and whose booking was never sent.</summary>
    public bool VoidUnsent(DateTimeOffset now)
    {
        if (Status != ShipmentStatus.Pending || CancellationRequestedAt is null)
            return false;

        Status = ShipmentStatus.Voided;
        TerminalAt = now;
        return true;
    }

    /// <summary>
    /// A booking that landed on a row voided or ended while it was pending, and that the carrier did not take back
    /// at once: kept as booked with its cancellation requested from the ending, so the fulfilment claim asks again
    /// on its ladder.
    /// </summary>
    public bool KeepUnreturnedBooking(string carrierReference, string trackingNumber, DateTimeOffset now)
    {
        if (Status is not (ShipmentStatus.Voided or ShipmentStatus.Unfulfillable) || CarrierReference is not null)
            return false;

        Require(carrierReference, ShipmentLimits.MaxCarrierReferenceLength, "the carrier's reference");
        Require(trackingNumber, ShipmentLimits.MaxTrackingNumberLength, "a tracking number");

        Status = ShipmentStatus.Booked;
        CarrierReference = carrierReference;
        TrackingNumber = trackingNumber;
        CancellationRequestedAt ??= TerminalAt ?? now;
        TerminalAt = null;
        UnfulfillableReason = null;
        NextPollAt = now;

        // Due from the keep, not the void, so the overdue gauge ages it from when the claim could first take it.
        NextAttemptAt = now;
        return true;
    }

    public bool CarrierCancelled(DateTimeOffset now)
    {
        if (Status != ShipmentStatus.Booked || CancellationRequestedAt is null)
            return false;

        Status = ShipmentStatus.Voided;
        TerminalAt = now;

        // Unscheduled, so the tracking claim's index holds only rows it may take.
        NextPollAt = null;
        return true;
    }

    /// <summary>The parcel has gone, or the carrier did not answer within the give-up age (ADR-054).</summary>
    public bool CarrierRefusedCancellation(DateTimeOffset now)
    {
        if (Status != ShipmentStatus.Booked || CancellationRequestedAt is null || CancellationRefusedAt is not null)
            return false;

        CancellationRefusedAt = now;
        return true;
    }

    /// <summary>A booked or despatched shipment past ADR-054's tracking age ends here and raises nothing.</summary>
    public bool Abandon(DateTimeOffset now)
    {
        if (Status is not (ShipmentStatus.Booked or ShipmentStatus.Dispatched))
            return false;

        Status = ShipmentStatus.Abandoned;
        TerminalAt = now;
        NextPollAt = null;
        return true;
    }

    /// <summary>Applies one carrier arrival, kept up to the bound, and says if it moved the shipment.</summary>
    public bool Record(string carrierEventId, TrackingStatus status, DateTimeOffset occurredAt, DateTimeOffset now)
    {
        Require(carrierEventId, ShipmentLimits.MaxCarrierEventIdLength, "the carrier's event id");

        // The key makes a repeated page free, compared as the table compares it, so nothing is refused at commit.
        if (_trackingEvents.Any(e => SameEventId(e.CarrierEventId, carrierEventId)))
            return false;

        // Every poll loads them all, so past the bound a new one is not kept; its status still applies, as a
        // delivery must land however many scans came before it.
        if (_trackingEvents.Count < ShipmentLimits.MaxTrackingEvents)
            _trackingEvents.Add(new TrackingEvent(Id, carrierEventId, status, occurredAt, now));

        // The events carry the recording instant, not the carrier's: §13.3's lag is measured from the raise.
        return status switch
        {
            TrackingStatus.Collected => Dispatch(now),
            TrackingStatus.Delivered => Deliver(now),
            _ => false,
        };
    }

    /// <summary>Drops the fulfilment pass's lease and resets its backoff, the claim itself being raw SQL.</summary>
    /// <remarks>A lease that lapsed and was claimed again is left to the pass now holding it (ADR-052).</remarks>
    public void ReleaseClaim(DateTimeOffset lease)
    {
        Release(lease);
        Attempts = 0;
    }

    /// <summary>Drops the tracking pass's lease, resets its backoff, and schedules a live row's poll.</summary>
    /// <remarks><c>Attempts</c> is the fulfilment pass's, and this pass leaves it alone (ADR-054).</remarks>
    public void PollApplied(DateTimeOffset nextPollAt, DateTimeOffset lease)
    {
        NextPollAt = Status is ShipmentStatus.Booked or ShipmentStatus.Dispatched ? nextPollAt : null;
        Release(lease);
        PollAttempts = 0;
    }

    // The SQL back-offs' AND LockedUntil = @Lease, held here because both commits load the row after any reclaim.
    private void Release(DateTimeOffset lease)
    {
        if (LockedUntil == lease)
            LockedUntil = null;
    }

    private bool Dispatch(DateTimeOffset now)
    {
        if (Status != ShipmentStatus.Booked)
            return false;

        Status = ShipmentStatus.Dispatched;
        Raise(new ShipmentDispatchedDomainEvent(Id, OrderId, TrackingNumber!, now));
        return true;
    }

    private bool Deliver(DateTimeOffset now)
    {
        if (Status is not (ShipmentStatus.Booked or ShipmentStatus.Dispatched))
            return false;

        // The despatch first when it was never raised, so the two events keep their order.
        if (Status == ShipmentStatus.Booked)
            Dispatch(now);

        Status = ShipmentStatus.Delivered;
        TerminalAt = now;
        Raise(new ShipmentDeliveredDomainEvent(Id, OrderId, TrackingNumber!, now));
        return true;
    }

    /// <summary>Throws: the adapter bounds what the carrier sends, so an oversized value is a defect.</summary>
    private static void Require(string value, int maxLength, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException($"A shipment needs {what}.");

        if (value.Length > maxLength)
            throw new DomainException($"{what} is longer than {maxLength} characters; the adapter bounds it.");
    }

    /// <summary>Case-sensitive as the binary collation, and blind to trailing spaces as SQL Server is.</summary>
    private static bool SameEventId(string left, string right) =>
        string.Equals(left.TrimEnd(' '), right.TrimEnd(' '), StringComparison.Ordinal);
}
