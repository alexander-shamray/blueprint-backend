using System.Diagnostics;
using Common.Application;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shipping.Application.Addresses;
using Shipping.Application.Carrier;
using Shipping.Application.Privacy;
using Shipping.Application.Privacy.EndWaitingShipment;
using Shipping.Application.Shipments;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Carrier;

namespace Shipping.Infrastructure.Fulfilment;

/// <summary>Claims a shipment under a lease, reads its address, books it, and services a cancellation.</summary>
/// <remarks>
/// Each call sits outside any unit of work, as ADR-052's read does, so no transaction spans a third party's
/// latency; a crash before the commit repeats the call under the same key.
/// </remarks>
public sealed class FulfilmentWorker(
    IServiceScopeFactory scopes,
    ILogger<FulfilmentWorker> log,
    IOptions<CarrierPacingOptions> pacing,
    TimeProvider clock,
    FulfilmentSignal wake,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    // Written by the timer's pass alone, never by RunOnceAsync, which tests run side by side.
    private bool _passClaimed;

    /// <summary>The name an operator lists to switch the booking pass off (ADR-113).</summary>
    public const string Name = "fulfilment-worker";

    /// <summary>One by default: a row costs up to three calls, and the lease must outlive each row's turn.</summary>
    /// <remarks><see cref="CarrierPacingOptions"/> carries the batch a host runs on (ADR-157).</remarks>
    public const int ClaimBatchSize = 1;

    /// <summary>An erasure writes the row twice and a cancellation once, so all three may land under one pass.</summary>
    private const int PendingCommitAttempts = 4;

    /// <summary>By default longer than a pass's three calls, so a slow pass is not re-claimed under itself.</summary>
    public const int LeaseSeconds = 60;

    /// <summary>ADR-052's terminal outcome with a reason of its own, apart from a refusal's.</summary>
    public const string GaveUpReason = "gave_up";

    private static readonly Action<ILogger, Guid, Guid, Exception?> PassFailed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Error,
            new EventId(1, nameof(PassFailed)),
            "Fulfilment pass for shipment {ShipmentId} on order {OrderId} failed; the row backs off.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> Superseded =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Warning,
            new EventId(2, nameof(Superseded)),
            "Shipment {ShipmentId} on order {OrderId} was voided during its booking; the booking was handed back.");

    private static readonly Action<ILogger, Exception?> ClaimFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(3, nameof(ClaimFailed)),
            "Fulfilment claim failed; retrying next tick.");

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> Orphaned =
        LoggerMessage.Define<Guid, Guid, string>(
            LogLevel.Error,
            new EventId(4, nameof(Orphaned)),
            "Shipment {ShipmentId} on order {OrderId} was voided during its booking, and carrier booking " +
            "{CarrierReference} could not be handed back or kept for another try; it needs cancelling at the carrier.");

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> BookingUncommitted =
        LoggerMessage.Define<Guid, Guid, string>(
            LogLevel.Error,
            new EventId(5, nameof(BookingUncommitted)),
            "Shipment {ShipmentId} on order {OrderId} was booked as carrier booking {CarrierReference}, but the " +
            "booking was not committed; if the row is voided or given up before a pass books it again, it needs " +
            "cancelling at the carrier.");

    private static readonly Action<ILogger, Guid, Guid, TimeSpan, Exception?> GaveUp =
        LoggerMessage.Define<Guid, Guid, TimeSpan>(
            LogLevel.Warning,
            new EventId(6, nameof(GaveUp)),
            "Shipment {ShipmentId} on order {OrderId} was pending past its give-up age of {GiveUpAge}; it is " +
            "unfulfillable and will not be retried.");

    private static readonly Action<ILogger, Guid, Guid, TimeSpan, Exception?> GaveUpCancellation =
        LoggerMessage.Define<Guid, Guid, TimeSpan>(
            LogLevel.Warning,
            new EventId(7, nameof(GaveUpCancellation)),
            "The carrier did not answer the cancellation of shipment {ShipmentId} on order {OrderId} within its " +
            "give-up age of {GiveUpAge}; it is recorded as refused, and tracking goes on.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> BackOffFailed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Error,
            new EventId(8, nameof(BackOffFailed)),
            "Backing off shipment {ShipmentId} on order {OrderId} failed; it is tried again when its lease lapses.");

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> HandBackDeferred =
        LoggerMessage.Define<Guid, Guid, string>(
            LogLevel.Warning,
            new EventId(9, nameof(HandBackDeferred)),
            "Shipment {ShipmentId} on order {OrderId} was voided during its booking, and carrier booking " +
            "{CarrierReference} was not handed back yet; it is kept as booked with its cancellation requested.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> BookingUnknown =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Warning,
            new EventId(10, nameof(BookingUnknown)),
            "Shipment {ShipmentId} on order {OrderId} was ended without the carrier's answer to a booking an earlier " +
            "pass may have sent; look for one at the carrier and cancel it there.");

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => pacing.Value.FulfilmentTick;

    protected override IPassWake Wake => wake;

    // Any claim, booked or failed: a batch a tick is the pace the carrier is pressed at, so a pass that took rows
    // has spent the tick's, and a carrier that is down is asked at the tick's pace as before (ADR-157, ADR-233).
    protected override bool PassStalled => _passClaimed;

    protected override TimeProvider TimerClock => clock;

    protected override async Task RunPassAsync(CancellationToken stoppingToken)
    {
        // Before the claim, so a pass whose claim throws does not leave the last pass's answer standing.
        _passClaimed = false;
        _passClaimed = (await PassAsync(stoppingToken)).Claimed > 0;
    }

    protected override void OnPassFailed(Exception exception) => ClaimFailed(log, exception);

    /// <summary>One claim-and-fulfil pass, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct) => (await PassAsync(ct)).Moved;

    private async Task<(int Claimed, int Moved)> PassAsync(CancellationToken ct)
    {
        await using AsyncServiceScope claimScope = scopes.CreateAsyncScope();
        FulfilmentClaims claims = claimScope.ServiceProvider.GetRequiredService<FulfilmentClaims>();

        // On the stop's token, as the rows are: a stop between the lease's commit and its read holds the batch for
        // LeaseSeconds, the cost a stop already puts on every row it cuts short, and nothing is lost.
        IReadOnlyList<FulfilmentWork> claimed = await claims.ClaimAsync(ct);

        int moved = 0;

        foreach (FulfilmentWork work in claimed)
        {
            // A child of the write that asked for this pass, so the carrier's calls and what the commit stages join
            // that trace; parent rather than link, as the outbox argues, the wait in the table being real (§9.4).
            using Activity? span = new StagedTrace(work.TraceParent, work.TraceState).StartClaimed("shipment fulfil");
            span?.SetTag("shipping.shipment.id", work.Id);

            // A scope per row, so a row that throws mid-write hands the next none of its tracked state.
            await using AsyncServiceScope row = scopes.CreateAsyncScope();

            try
            {
                if (await FulfilAsync(row.ServiceProvider, work, ct))
                    moved++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                span?.SetStatus(ActivityStatusCode.Error);

                // The token again: an outage, a refused credential and a defect all back the row off.
                PassFailed(log, work.Id, work.OrderId, ex);

                // Its own catch, so a database fault here is named as the backoff's rather than the claim's.
                try
                {
                    await claims.FailAsync(work.Id, work.LockedUntil, ct);
                }
                catch (Exception backOff) when (!ct.IsCancellationRequested)
                {
                    BackOffFailed(log, work.Id, work.OrderId, backOff);
                }
            }
        }

        return (claimed.Count, moved);
    }

    /// <summary>One leased row; internal so a suite can hand it the row a repeated commit reloads.</summary>
    internal async Task<bool> FulfilAsync(IServiceProvider sp, FulfilmentWork work, CancellationToken ct)
    {
        ShipmentId id = new(work.Id);
        OrderId order = new(work.OrderId);
        ICarrierGateway carrier = sp.GetRequiredService<ICarrierGateway>();
        TimeSpan giveUpAge = sp.GetRequiredService<IOptions<FulfilmentOptions>>().Value.GiveUpAge!.Value;
        DateTimeOffset now = sp.GetRequiredService<TimeProvider>().GetUtcNow();

        if (work.Status == nameof(ShipmentStatus.Booked))
        {
            // Asked before the carrier is, and recorded as its refusal (ADR-054).
            if (now - work.CancellationRequestedAt!.Value >= giveUpAge)
            {
                CommitOutcome ended = await CommitAsync(
                    sp,
                    id,
                    work.LockedUntil,
                    (shipment, at) => shipment.CarrierRefusedCancellation(at),
                    ct);

                if (ended.Moved)
                    GaveUpCancellation(log, work.Id, work.OrderId, giveUpAge, null);

                return ended.Moved;
            }

            CancellationResult cancellation =
                await carrier.CancelAsync(new CancellationRequest(id, work.CarrierReference!), ct);

            CommitOutcome answered = await CommitAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => cancellation switch
                {
                    CancellationResult.Cancelled => shipment.CarrierCancelled(now),
                    CancellationResult.TooLate => shipment.CarrierRefusedCancellation(now),
                    _ => throw new InvalidOperationException(
                        $"Unknown cancellation answer {cancellation.GetType().Name}.")
                },
                ct);

            return answered.Moved;
        }

        // Asked before the owner or the carrier is: by this age the saga has raised the order for review (ADR-052).
        // The contact row stays, to go on ShippingRetentionService's window like any terminal shipment's.
        if (now - work.CreatedAt >= giveUpAge)
        {
            CommitOutcome abandoned = await CommitPendingAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => shipment.MarkUnfulfillable(GaveUpReason, now),
                ct);

            if (abandoned.Moved)
                GaveUp(log, work.Id, work.OrderId, giveUpAge, null);

            // The review a cancelled order raises names no booking (ADR-054), so this line is what leads to one.
            if (abandoned.Moved && work.CancellationRequestedAt is not null)
                BookingUnknown(log, work.Id, work.OrderId, null);

            return abandoned.Moved;
        }

        IDeliveryAddressStore store = sp.GetRequiredService<IDeliveryAddressStore>();
        DeliveryAddress? address = await store.GetAsync(order, ct);

        // Without the address no key can be repeated, and none is asked for on a cancelled order's account. Ordinarily
        // none was ever saved and so nothing sent, but an erasure may have deleted one a booking had carried.
        if (address is null && work.CancellationRequestedAt is not null)
        {
            CommitOutcome unsent = await CommitPendingAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => shipment.VoidUnsent(now),
                ct);

            if (unsent.Moved)
                BookingUnknown(log, work.Id, work.OrderId, null);

            return unsent.Moved;
        }

        if (address is null)
        {
            AddressLookup lookup = await sp.GetRequiredService<IDeliveryAddressSource>().GetAsync(order, ct);

            if (lookup is AddressLookup.NoSuchOrder)
            {
                // Terminal and not retried: ADR-052's fifth row.
                CommitOutcome unfulfillable = await CommitPendingAsync(
                    sp,
                    id,
                    work.LockedUntil,
                    (shipment, now) => shipment.MarkUnfulfillable("no_such_order", now),
                    ct);

                if (unfulfillable.Moved && work.TakenBefore)
                    BookingUnknown(log, work.Id, work.OrderId, null);

                return unfulfillable.Moved;
            }

            AddressLookup.Found found = (AddressLookup.Found)lookup;
            address = found.Address;

            // Committed before the booking, so a pass repeated after a crash does not read it twice (ADR-052).
            await store.SaveAsync(
                order,
                found.CustomerId,
                address,
                sp.GetRequiredService<TimeProvider>().GetUtcNow(),
                ct);
        }

        // Asked of the row, whichever pass saved it and after the save, so an erasure committing at any moment has
        // deleted the row or is seen here; the owner may not have anonymised the order yet, and a row left would
        // outlive an erasure reported done.
        Guid? holder = await store.CustomerAsync(order, ct);

        // Taken by an erasure since it was read, which ends the shipment; the lease lapses and a later pass finds out.
        if (holder is null)
            return false;

        // The address was read from the owner after the shipment existed, so no later instant is safe (ADR-139).
        if (await sp.GetRequiredService<IErasedSubjects>()
                .IsErasedAsync(holder.Value, work.PlacedAfter, work.CreatedAt, ct))
        {
            await store.DeleteAsync(order, ct);

            CommitOutcome erased = await CommitPendingAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => shipment.MarkUnfulfillable(EndWaitingShipmentHandler.Reason, now),
                ct);

            if (erased.Moved && work.TakenBefore)
                BookingUnknown(log, work.Id, work.OrderId, null);

            return erased.Moved;
        }

        BookingResult booking = await carrier.BookAsync(new BookingRequest(id, order, address), ct);

        if (booking is BookingResult.Refused refused)
        {
            CommitOutcome declined = await CommitPendingAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => shipment.MarkUnfulfillable(refused.Reason, now),
                ct);

            return declined.Moved;
        }

        BookingResult.Booked booked = (BookingResult.Booked)booking;

        CommitOutcome committed;

        try
        {
            committed = await CommitPendingAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => shipment.Book(booked.Reference, booked.TrackingNumber, now),
                ct);
        }
        catch (Exception ex)
        {
            // The row backs off without the reference, and an erasure may end it before a rebooking.
            BookingUncommitted(log, work.Id, work.OrderId, booked.Reference, ex);
            throw;
        }

        // The reloaded row decides, not the move: a refused move also comes back when the strategy repeated a
        // commit whose acknowledgement was lost (§6.3), and that row holds this booking. A row ended meanwhile
        // is not that row, and the booking on it is handed back.
        if (committed.Status is ShipmentStatus.Booked)
            return true;

        if (committed.Status is not (ShipmentStatus.Voided or ShipmentStatus.Unfulfillable))
            return false;

        await HandBackAsync(sp, carrier, id, work, booked, ct);

        return false;
    }

    /// <summary>Hands back a booking made while the order was cancelled; one the carrier keeps is kept here.</summary>
    private async Task HandBackAsync(
        IServiceProvider sp,
        ICarrierGateway carrier,
        ShipmentId id,
        FulfilmentWork work,
        BookingResult.Booked booked,
        CancellationToken ct)
    {
        CancellationResult result;

        try
        {
            result = await carrier.CancelAsync(new CancellationRequest(id, booked.Reference), ct);
        }
        catch (Exception ex)
        {
            await KeepUnreturnedAsync(sp, id, work, booked, ex, ct);
            return;
        }

        if (result is CancellationResult.Cancelled)
            Superseded(log, work.Id, work.OrderId, null);
        else
            await KeepUnreturnedAsync(sp, id, work, booked, null, ct);
    }

    // Kept on the row rather than only in a log: the claim then asks the carrier again on its ladder, and a too-late
    // answer is recorded as any refused cancellation is. Only a commit that fails here leaves the booking unrecorded.
    private async Task KeepUnreturnedAsync(
        IServiceProvider sp,
        ShipmentId id,
        FulfilmentWork work,
        BookingResult.Booked booked,
        Exception? cause,
        CancellationToken ct)
    {
        // Not on the pass's token: a stop that cancelled the hand-back must not also lose the booking it made.
        try
        {
            await CommitAsync(
                sp,
                id,
                work.LockedUntil,
                (shipment, now) => shipment.KeepUnreturnedBooking(booked.Reference, booked.TrackingNumber, now),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            Orphaned(log, work.Id, work.OrderId, booked.Reference, ex);
            return;
        }

        HandBackDeferred(log, work.Id, work.OrderId, booked.Reference, cause);
    }

    /// <summary>
    /// A Pending row's commit, made again when a cancellation or an erasure wrote it between reload and save, since
    /// the strategy does not retry a conflict. Bounded, as a row still written after that many tries is a fault.
    /// </summary>
    private static async Task<CommitOutcome> CommitPendingAsync(
        IServiceProvider sp,
        ShipmentId id,
        DateTimeOffset lease,
        Func<Shipment, DateTimeOffset, bool> move,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await CommitAsync(sp, id, lease, move, ct);
            }
            catch (DbUpdateConcurrencyException) when (attempt < PendingCommitAttempts)
            {
                // Reloaded by the next try, which decides on what the other writer left.
            }
        }
    }

    private static async Task<CommitOutcome> CommitAsync(
        IServiceProvider sp,
        ShipmentId id,
        DateTimeOffset lease,
        Func<Shipment, DateTimeOffset, bool> move,
        CancellationToken ct)
    {
        IUnitOfWork unitOfWork = sp.GetRequiredService<IUnitOfWork>();

        return await unitOfWork.ExecuteAsync(
            async inner =>
            {
                Shipment shipment = await sp.GetRequiredService<IShipmentRepository>().GetAsync(id, inner) ??
                    throw new InvalidOperationException($"Shipment {id.Value} was claimed and is now absent.");

                bool moved = move(shipment, sp.GetRequiredService<TimeProvider>().GetUtcNow());

                // Released whatever the move decided, so a finished row does not hold its lease until it lapses.
                shipment.ReleaseClaim(lease);
                await unitOfWork.SaveChangesAsync(inner);

                return new CommitOutcome(moved, shipment.Status);
            },
            ct);
    }

    /// <summary>What the move decided, and the status of the row the last attempt reloaded.</summary>
    private readonly record struct CommitOutcome(bool Moved, ShipmentStatus Status);
}
