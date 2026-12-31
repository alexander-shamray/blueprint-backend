using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;

namespace Ordering.Application.Fulfilment;

/// <summary>What an order's fulfilment does about each event; §9.6's diagram is this class's specification.</summary>
/// <remarks>Pure: the time comes in with the event, and what is to be done goes out as effects (ADR-442). Every
/// stage names what it ignores, and anything it does not name is refused.</remarks>
public sealed class OrderFulfilmentDecisions(FulfilmentDelays delays)
{
    // Payments needs it to ask the provider, so the wait for an attempt's end is never shorter.
    private static readonly TimeSpan ShortestPaymentEndWait = TimeSpan.FromMinutes(1);

    /// <param name="order">What the fulfilment holds.</param>
    /// <param name="happened">An integration event, or a <see cref="TimerRanOut"/>.</param>
    /// <param name="now">The time it arrived.</param>
    public FulfilmentDecision Decide(OrderFulfilment order, object happened, DateTimeOffset now) =>
        order.Stage switch
        {
            FulfilmentStage.Initial => InInitial(order, happened, now),
            FulfilmentStage.AwaitingStock => InAwaitingStock(order, happened, now),
            FulfilmentStage.AwaitingPayment => InAwaitingPayment(order, happened, now),
            FulfilmentStage.EndingPayment => InEndingPayment(order, happened, now),
            FulfilmentStage.AwaitingPrice => InAwaitingPrice(order, happened, now),
            FulfilmentStage.AwaitingConfirmation => InAwaitingConfirmation(order, happened, now),
            FulfilmentStage.Confirmed => InConfirmed(order, happened),
            FulfilmentStage.Compensating => InCompensating(order, happened),
            _ => throw new ArgumentOutOfRangeException(nameof(order), order.Stage, "No such stage.")
        };

    private FulfilmentDecision InInitial(OrderFulfilment order, object happened, DateTimeOffset now) =>
        happened switch
        {
            OrderPlaced placed => Enter(
                order with
                {
                    OrderId = placed.OrderId,
                    Total = placed.TotalAmount,
                    AuthorisationAmount = placed.AuthorisationAmount,
                    Currency = placed.Currency,
                    StartedAt = placed.OccurredAt,
                    PriceHeldUntil = placed.PriceHeldUntil,
                    PriceLimit = placed.PriceLimit
                },
                FulfilmentStage.AwaitingStock,
                now,
                new ArmTimer(FulfilmentTimer.Stock, delays.Stock),
                // Mapped, not forwarded: ReserveStock owns its line type, so versioning OrderPlaced does not version
                // Inventory's command.
                ToInventory(
                    new ReserveStock(
                        placed.OrderId,
                        [
                            .. placed.Lines.Select(l =>
                                new StockLine(l.ProductId, l.Quantity) { LocationId = l.LocationId })
                        ]))),

            _ => Refuse(order)
        };

    private FulfilmentDecision InAwaitingStock(OrderFulfilment order, object happened, DateTimeOffset now) =>
        happened switch
        {
            // Withheld once a cancellation is observed (§9.6); the stock timer stays armed to bound the wait for it.
            StockReserved when order.CancellationObserved => Take(order),

            StockReserved => AwaitPayment(order, now, new DisarmTimer(FulfilmentTimer.Stock), Authorise(order)),

            StockReservationFailed => Take(
                order,
                new DisarmTimer(FulfilmentTimer.Stock),
                ToOrdering(new CancelOrder(order.OrderId, CancelReasons.OutOfStock)),
                new Finish()),

            TimerRanOut { Timer: FulfilmentTimer.Stock } => Take(
                order,
                ToOrdering(new CancelOrder(order.OrderId, CancelReasons.StockTimeout)),
                new Finish()),

            // Compensates rather than finishing, so the release keeps its timeout (§9.6).
            OrderCancelled cancelled =>
                Compensate(order, cancelled.Reason, now, new DisarmTimer(FulfilmentTimer.Stock)),

            StockReleased => ObserveCancellation(order),

            _ => Refuse(order)
        };

    private FulfilmentDecision InAwaitingPayment(OrderFulfilment order, object happened, DateTimeOffset now) =>
        happened switch
        {
            PaymentAuthorised authorised => Paid(order, authorised, now),

            PaymentDeclined => Declined(order, now),

            OrderCancelled cancelled => CancelledUnpaid(order, cancelled, now),

            StockReleased => ObserveCancellation(order),

            TimerRanOut { Timer: FulfilmentTimer.Payment } expired => PaymentWaitEnded(order, expired, now),

            OrderPriceHoldExtended extended => HoldExtended(order, extended, now),

            OrderPricesMoved moved => PricesMoved(order, moved, now),

            // Inventory answers a ReserveStock it is handed twice again, under a message id the inbox cannot know.
            StockReserved => Ignore(order),

            // What the attempt before this one was told, delivered again, and the timers it left.
            PaymentAttemptEnded or OrderPriceProposed or OrderRepriced => Ignore(order),
            TimerRanOut { Timer: FulfilmentTimer.PaymentEnd or FulfilmentTimer.Price } => Ignore(order),

            _ => Refuse(order)
        };

    private FulfilmentDecision InEndingPayment(OrderFulfilment order, object happened, DateTimeOffset now) =>
        happened switch
        {
            // An attempt that is being ended may have been paid first, and a verdict then means what it always did.
            PaymentAuthorised authorised => Paid(order, authorised, now),

            PaymentDeclined => Declined(order, now),

            OrderCancelled cancelled => CancelledUnpaid(order, cancelled, now),

            StockReleased => ObserveCancellation(order),

            PaymentAttemptEnded ended => AttemptEnded(order, ended, now),

            // Payments did not say in time, so its verdict stays owed and the order ends as an unpaid one does.
            TimerRanOut { Timer: FulfilmentTimer.PaymentEnd } expired =>
                expired.ArmedFor == order.PaymentEndWaitEndsAt ? PaymentTimedOut(order, now) : Take(order),

            // The reservation answered again, the comparison's answers delivered again, and the hold's own timer.
            StockReserved => Ignore(order),
            OrderPriceHoldExtended or OrderPricesMoved or OrderPriceProposed or OrderRepriced => Ignore(order),
            TimerRanOut { Timer: FulfilmentTimer.Payment or FulfilmentTimer.Price } => Ignore(order),

            _ => Refuse(order)
        };

    // No payment is under way here, so a verdict is refused: it is money nobody can account for.
    private FulfilmentDecision InAwaitingPrice(OrderFulfilment order, object happened, DateTimeOffset now) =>
        happened switch
        {
            // Nothing moves the wait once the order was told it is over.
            OrderPriceProposed proposed =>
                !order.PriceCheckPending && proposed.Attempt == order.PaymentAttempt + 1
                    ? AwaitAnswer(order, proposed.ExpiresAt, now)
                    : Take(order),

            OrderRepriced repriced => Repriced(order, repriced, now),

            TimerRanOut { Timer: FulfilmentTimer.Price } expired => PriceWaitEnded(order, expired, now),

            // The customer's, or the order's own at the end of the question. Only the stock is owed.
            OrderCancelled cancelled =>
                Compensate(order, cancelled.Reason, now, new DisarmTimer(FulfilmentTimer.Price)),

            StockReleased => ObserveCancellation(order),

            // The reservation answered again, the attempt that ended delivered again, and the timers it left.
            StockReserved => Ignore(order),
            OrderPriceHoldExtended or OrderPricesMoved or PaymentAttemptEnded => Ignore(order),
            TimerRanOut { Timer: FulfilmentTimer.Payment or FulfilmentTimer.PaymentEnd } => Ignore(order),

            _ => Refuse(order)
        };

    // ConfirmOrder is in flight and nothing downstream knows yet (§9.6).
    private FulfilmentDecision InAwaitingConfirmation(OrderFulfilment order, object happened, DateTimeOffset now) =>
        happened switch
        {
            // The first moment a despatch can be expected. An observed cancellation still moves on, raising its row.
            OrderConfirmed => Enter(
                order,
                FulfilmentStage.Confirmed,
                now,
                [
                    new DisarmTimer(FulfilmentTimer.Confirmation),
                    .. ReviewOfObservedCancellation(order),
                    new ArmTimer(FulfilmentTimer.Despatch, delays.Despatch)
                ]),

            // No escalation here: Payments voids off OrderCancelled itself (§9.6).
            OrderCancelled cancelled =>
                Compensate(order, cancelled.Reason, now, new DisarmTimer(FulfilmentTimer.Confirmation)),

            // Out of moves with the card authorised, which wants a person (§9.6).
            TimerRanOut { Timer: FulfilmentTimer.Confirmation } => Take(
                order,
                Review(order, ReviewReasons.NotConfirmed),
                new Finish()),

            // Shipping can beat the acknowledgement (§3.2), and a despatch proves the confirmation committed.
            ShipmentDispatched dispatched => Despatched(order, dispatched, FulfilmentTimer.Confirmation),

            StockReleased => ObserveCancellation(order),

            // The reservation answered again, and answers about a price that came after the payment settled it.
            StockReserved => Ignore(order),
            OrderPriceHoldExtended or OrderPricesMoved or OrderPriceProposed or OrderRepriced => Ignore(order),
            PaymentAttemptEnded => Ignore(order),

            _ => Refuse(order)
        };

    private static FulfilmentDecision InConfirmed(OrderFulfilment order, object happened) =>
        happened switch
        {
            ShipmentDispatched dispatched => Despatched(order, dispatched, FulfilmentTimer.Despatch),

            // Escalation, not compensation: a human now owns the order.
            TimerRanOut { Timer: FulfilmentTimer.Despatch } => Take(
                order,
                Review(order, ReviewReasons.NotDespatched),
                new Finish()),

            // Escalates without ReleaseStock, since a despatch may be moving (§9.6, ADR-029).
            OrderCancelled => Take(
                order,
                new DisarmTimer(FulfilmentTimer.Despatch),
                Review(order, ReviewReasons.CancelledAfterConfirmation),
                new Finish()),

            StockReleased => ObserveCancellation(order),

            // A second one is §9.5's unrecorded redelivery or a rollout's copy, absorbed here only (§9.6).
            OrderConfirmed => Ignore(order),

            // AwaitingConfirmation's late answers, later still.
            StockReserved => Ignore(order),
            OrderPriceHoldExtended or OrderPricesMoved or OrderPriceProposed or OrderRepriced => Ignore(order),
            PaymentAttemptEnded => Ignore(order),

            _ => Refuse(order)
        };

    // Two halves are owed, and every exit asks about the other before finishing (ADR-025).
    private static FulfilmentDecision InCompensating(OrderFulfilment order, object happened) =>
        happened switch
        {
            // The order is cancelled now and does not wait on Payments; what waits is the fulfilment.
            StockReleased => Settle(
                order with { StockReleaseSettled = true },
                new DisarmTimer(FulfilmentTimer.Release),
                ToOrdering(new CancelOrder(order.OrderId, order.CancelReason!))),

            // Cancelled regardless; the stranded reservation is Inventory's to resolve, so it is escalated.
            TimerRanOut { Timer: FulfilmentTimer.Release } => Settle(
                order with { StockReleaseSettled = true },
                ToOrdering(new CancelOrder(order.OrderId, order.CancelReason!)),
                Review(order, ReviewReasons.StockNotReleased)),

            // Money after the cancellation: owed a row, not a pager, since §3.2 gives Ordering no refund command.
            PaymentAuthorised => Settle(
                order with { PaymentVerdictOutstanding = false },
                new DisarmTimer(FulfilmentTimer.Payment),
                Review(order, ReviewReasons.PaymentAuthorisedDuringCompensation)),

            // No money moved, so no row.
            PaymentDeclined => Settle(
                order with { PaymentVerdictOutstanding = false },
                new DisarmTimer(FulfilmentTimer.Payment)),

            // As good as a decline. An earlier attempt's says nothing of the one that is owed.
            PaymentAttemptEnded ended => ended.Attempt == order.PaymentAttempt
                ? Settle(
                    order with { PaymentVerdictOutstanding = false },
                    new DisarmTimer(FulfilmentTimer.Payment))
                : Take(order),

            // The one exit that ends the wait without an answer, and raises no row: an authorisation abandoned on a
            // cancelled order is the ordinary case, and one landing afterwards faults (§9.6).
            TimerRanOut { Timer: FulfilmentTimer.Payment } expired => IsCurrentPaymentWait(order, expired)
                ? Settle(order with { PaymentVerdictOutstanding = false })
                : Take(order),

            // Proves AwaitingConfirmation cancelled on a false premise (§9.6).
            OrderConfirmed => Take(order, Review(order, ReviewReasons.CancelledAfterConfirmation)),

            // The parcel of that order left. The order raises the review itself (ADR-437), and the stock is still owed.
            ShipmentDispatched dispatched => Take(
                order,
                ToOrdering(new MarkOrderShipped(order.OrderId, dispatched.TrackingNumber))),

            // A cancellation is already the outcome, and Order.Cancel is idempotent.
            OrderCancelled => Ignore(order),

            // Absorbed on ADR-024's contract: Inventory refuses a reserve that follows the release it answered.
            StockReserved or StockReservationFailed => Ignore(order),

            // The wait the prices were compared or changed for is over, and so are its timers.
            OrderPriceHoldExtended or OrderPricesMoved or OrderPriceProposed or OrderRepriced => Ignore(order),
            TimerRanOut { Timer: FulfilmentTimer.PaymentEnd or FulfilmentTimer.Price } => Ignore(order),

            _ => Refuse(order)
        };

    /// <summary>The authorisation in either stage that may still be paid.</summary>
    /// <remarks>Sends <c>ConfirmOrder</c>; the order's own <c>OrderConfirmed</c> is what confirms it (§9.6). After an
    /// observed cancellation it escalates and stays, with the stage's timer left armed to bound a fulfilment whose
    /// <c>OrderCancelled</c> never arrives.</remarks>
    private FulfilmentDecision Paid(OrderFulfilment order, PaymentAuthorised authorised, DateTimeOffset now)
    {
        OrderFulfilment paid = order with { PaymentVerdictOutstanding = false };

        return order.CancellationObserved
            ? Take(paid, Review(order, ReviewReasons.PaymentAuthorisedDuringCompensation))
            : Enter(
                paid,
                FulfilmentStage.AwaitingConfirmation,
                now,
                new DisarmTimer(FulfilmentTimer.Payment),
                new DisarmTimer(FulfilmentTimer.PaymentEnd),
                ToOrdering(
                    new ConfirmOrder(order.OrderId, authorised.Reference) { HeldAmount = authorised.Amount }),
                new ArmTimer(FulfilmentTimer.Confirmation, delays.Confirmation));
    }

    private FulfilmentDecision Declined(OrderFulfilment order, DateTimeOffset now) =>
        Compensate(
            order with { PaymentVerdictOutstanding = false },
            CancelReasons.PaymentDeclined,
            now,
            new DisarmTimer(FulfilmentTimer.Payment),
            new DisarmTimer(FulfilmentTimer.PaymentEnd));

    /// <summary>Leaves the payment timer armed, since Payments still owes a verdict (§9.6).</summary>
    /// <remarks>A held price's may have most of an hour to run, so that one is armed again at its usual length
    /// (§9.6).</remarks>
    private FulfilmentDecision CancelledUnpaid(OrderFulfilment order, OrderCancelled cancelled, DateTimeOffset now)
    {
        FulfilmentDecision compensating =
            Compensate(order, cancelled.Reason, now, new DisarmTimer(FulfilmentTimer.PaymentEnd));

        return order.PriceHeldUntil is null
            ? compensating
            : ArmPaymentWait(compensating, now + delays.Payment, now);
    }

    /// <summary>A held price's end asks the order whether the price still stands; the next expiry bounds the answer,
    /// and ends the wait where none came (§9.6).</summary>
    private FulfilmentDecision PaymentWaitEnded(OrderFulfilment order, TimerRanOut expired, DateTimeOffset now)
    {
        if (!IsCurrentPaymentWait(order, expired))
            return Take(order);

        if (order is not { PriceHeldUntil: not null, PriceCheckPending: false, CancellationObserved: false })
            return PaymentTimedOut(order, now);

        // Never past the order's limit.
        DateTimeOffset usual = now + delays.Payment;

        return ArmPaymentWait(
            Take(
                order with { PriceCheckPending = true },
                ToOrdering(new CheckHeldPrices(order.OrderId, order.PaymentAttempt))),
            order.PriceLimit < usual ? order.PriceLimit : usual,
            now);
    }

    /// <summary>The price stands, so the wait moves on and Payments is asked again.</summary>
    /// <remarks>It acknowledges a request it already has, and the customer who is paying notices nothing
    /// (ADR-425).</remarks>
    private FulfilmentDecision HoldExtended(
        OrderFulfilment order,
        OrderPriceHoldExtended extended,
        DateTimeOffset now)
    {
        if (order.CancellationObserved ||
            extended.Attempt != order.PaymentAttempt ||
            !(extended.PriceHeldUntil > order.PriceHeldUntil))
            return Take(order);

        return ArmPaymentWait(
            Take(
                order with { PriceHeldUntil = extended.PriceHeldUntil, PriceCheckPending = false },
                AuthoriseAttempt(order)),
            extended.PriceHeldUntil,
            now);
    }

    /// <summary>The price of the payment under way is no longer the shop's, so Payments is asked to end it.</summary>
    /// <remarks>The verdict stays owed, as the customer may have paid first (ADR-413).</remarks>
    private FulfilmentDecision PricesMoved(OrderFulfilment order, OrderPricesMoved moved, DateTimeOffset now)
    {
        if (!order.PriceCheckPending || moved.Attempt != order.PaymentAttempt)
            return Take(order);

        if (order.CancellationObserved)
            return PaymentTimedOut(order, now);

        // By the order's limit, but for the least Payments needs.
        DateTimeOffset usual = now + delays.PaymentEnd;
        DateTimeOffset shortest = now + ShortestPaymentEndWait;
        DateTimeOffset limit = order.PriceLimit > shortest ? order.PriceLimit.Value : shortest;
        DateTimeOffset ends = limit < usual ? limit : usual;

        return Enter(
            order with { PriceCheckPending = false, PaymentEndWaitEndsAt = ends },
            FulfilmentStage.EndingPayment,
            now,
            new DisarmTimer(FulfilmentTimer.Payment),
            ToPayments(new EndPaymentAttempt(order.OrderId, order.PaymentAttempt)),
            new ArmTimer(FulfilmentTimer.PaymentEnd, TimeLeft(ends, now), ends));
    }

    /// <summary>The only event a new price follows: until it, the attempt may still take the customer's money
    /// (ADR-413).</summary>
    private FulfilmentDecision AttemptEnded(OrderFulfilment order, PaymentAttemptEnded ended, DateTimeOffset now)
    {
        if (ended.Attempt != order.PaymentAttempt)
            return Take(order);

        OrderFulfilment unpaid = order with { PaymentVerdictOutstanding = false };
        DisarmTimer disarm = new(FulfilmentTimer.PaymentEnd);

        return order.CancellationObserved
            ? Compensate(unpaid, CancelReasons.PaymentTimeout, now, disarm)
            : Enter(
                unpaid with { PriceWaitEndsAt = order.PriceLimit },
                FulfilmentStage.AwaitingPrice,
                now,
                disarm,
                ToOrdering(new RepriceOrder(order.OrderId, order.PaymentAttempt + 1)),
                new ArmTimer(
                    FulfilmentTimer.Price,
                    order.PriceLimit is { } limit ? TimeLeft(limit, now) : delays.Payment,
                    order.PriceLimit));
    }

    private FulfilmentDecision Repriced(OrderFulfilment order, OrderRepriced repriced, DateTimeOffset now)
    {
        if (repriced.Attempt != order.PaymentAttempt + 1)
            return Take(order);

        DisarmTimer disarm = new(FulfilmentTimer.Price);

        if (order.CancellationObserved)
            return Compensate(order, CancelReasons.PaymentTimeout, now, disarm);

        OrderFulfilment next = order with
        {
            Total = repriced.TotalAmount,
            AuthorisationAmount = repriced.AuthorisationAmount,
            PaymentAttempt = repriced.Attempt,
            PriceHeldUntil = repriced.PriceHeldUntil,
            PriceCheckPending = false
        };

        return AwaitPayment(next, now, disarm, AuthoriseAttempt(next));
    }

    /// <summary>The order closes its own question, as it may just have been answered.</summary>
    /// <remarks>One more wait bounds its word, and is not cut to the limit, which has usually passed (§9.6).</remarks>
    private FulfilmentDecision PriceWaitEnded(OrderFulfilment order, TimerRanOut expired, DateTimeOffset now)
    {
        if (expired.ArmedFor != order.PriceWaitEndsAt)
            return Take(order);

        return order.PriceCheckPending || order.CancellationObserved
            ? Compensate(order, CancelReasons.PaymentTimeout, now)
            : AwaitAnswer(
                order with { PriceCheckPending = true },
                now + delays.Payment,
                now,
                ToOrdering(new ExpirePriceWait(order.OrderId, order.PaymentAttempt)));
    }

    private static FulfilmentDecision AwaitAnswer(
        OrderFulfilment order,
        DateTimeOffset ends,
        DateTimeOffset now,
        params FulfilmentEffect[] first) =>
        Take(
            order with { PriceWaitEndsAt = ends },
            [.. first, new ArmTimer(FulfilmentTimer.Price, TimeLeft(ends, now), ends)]);

    /// <summary>The payment wait ending with no verdict.</summary>
    /// <remarks>A decline's compensation, not its reason: a silent PSP is not a declined customer (§13.3). The
    /// obligation stays set and the wait is armed once more, bounding the hold (§9.6, ADR-025).</remarks>
    private FulfilmentDecision PaymentTimedOut(OrderFulfilment order, DateTimeOffset now) =>
        ArmPaymentWait(
            Compensate(order, CancelReasons.PaymentTimeout, now),
            order.PriceHeldUntil is null ? null : now + delays.Payment,
            now);

    /// <summary>Asks for the money and waits for it as long as the price is held.</summary>
    private FulfilmentDecision AwaitPayment(
        OrderFulfilment order,
        DateTimeOffset now,
        params FulfilmentEffect[] effects) =>
        ArmPaymentWait(
            // Recorded where the obligation is incurred (ADR-025).
            Enter(
                order with { PaymentVerdictOutstanding = true },
                FulfilmentStage.AwaitingPayment,
                now,
                effects),
            order.PriceHeldUntil,
            now);

    /// <summary>Adds the payment timer, for an instant or for its configured delay where there is none.</summary>
    /// <remarks>Stored and carried alike, since the timer armed before this one still arrives (ADR-021).</remarks>
    private FulfilmentDecision ArmPaymentWait(
        FulfilmentDecision decision,
        DateTimeOffset? endsAt,
        DateTimeOffset now) =>
        decision with
        {
            Order = decision.Order with { PaymentWaitEndsAt = endsAt },
            Effects =
            [
                .. decision.Effects,
                new ArmTimer(
                    FulfilmentTimer.Payment,
                    endsAt is { } ends ? TimeLeft(ends, now) : delays.Payment,
                    endsAt)
            ]
        };

    /// <summary>Whether an expiry is the wait's own, and not one armed before it (§9.6).</summary>
    private static bool IsCurrentPaymentWait(OrderFulfilment order, TimerRanOut expired) =>
        expired.ArmedFor is null || expired.ArmedFor == order.PaymentWaitEndsAt;

    /// <summary>Gives the stock back, and keeps the reason, as the event that brought it is gone by the exit.</summary>
    private FulfilmentDecision Compensate(
        OrderFulfilment order,
        string reason,
        DateTimeOffset now,
        params FulfilmentEffect[] first) =>
        Enter(
            order with { CancelReason = reason },
            FulfilmentStage.Compensating,
            now,
            [
                .. first,
                ToInventory(new ReleaseStock(order.OrderId)),
                new ArmTimer(FulfilmentTimer.Release, delays.Release)
            ]);

    /// <summary>Finishes once both halves have come to rest, which is not to say they succeeded (§9.6).</summary>
    private static FulfilmentDecision Settle(OrderFulfilment order, params FulfilmentEffect[] effects) =>
        order is { StockReleaseSettled: true, PaymentVerdictOutstanding: false }
            ? Take(order, [.. effects, new Finish()])
            : Take(order, effects);

    /// <remarks>Sent even after an observed cancellation, whose row goes with it: the order owns the answer
    /// (§5.4).</remarks>
    private static FulfilmentDecision Despatched(
        OrderFulfilment order,
        ShipmentDispatched dispatched,
        FulfilmentTimer waitedOn) =>
        Take(
            order,
            [
                new DisarmTimer(waitedOn),
                ToOrdering(new MarkOrderShipped(order.OrderId, dispatched.TrackingNumber)),
                .. ReviewOfObservedCancellation(order),
                new Finish()
            ]);

    /// <summary>Inventory's release beating this service's own <c>OrderCancelled</c>, recorded so the next step is
    /// withheld or raises its row (§9.6).</summary>
    private static FulfilmentDecision ObserveCancellation(OrderFulfilment order) =>
        Take(order with { CancellationObserved = true });

    private static FulfilmentEffect[] ReviewOfObservedCancellation(OrderFulfilment order) =>
        order.CancellationObserved ? [Review(order, ReviewReasons.CancelledAfterConfirmation)] : [];

    private static SendCommand Review(OrderFulfilment order, string reason) =>
        ToOrdering(new FlagOrderForReview(order.OrderId, reason));

    /// <summary>The first request, which names no attempt.</summary>
    private static SendCommand Authorise(OrderFulfilment order) => ToPayments(Authorisation(order));

    private static SendCommand AuthoriseAttempt(OrderFulfilment order) =>
        ToPayments(Authorisation(order) with { Attempt = order.PaymentAttempt });

    // No subject travels (ADR-028). The authorisation amount, not the total, so a line packed within its tolerance is
    // held (ADR-315).
    private static AuthorisePayment Authorisation(OrderFulfilment order) =>
        new(order.OrderId, order.AuthorisationAmount ?? order.Total, order.Currency!);

    private static SendCommand ToInventory(object command) => new(FulfilmentService.Inventory, command);

    private static SendCommand ToPayments(object command) => new(FulfilmentService.Payments, command);

    private static SendCommand ToOrdering(object command) => new(FulfilmentService.Ordering, command);

    /// <summary>What is left to an instant, and nothing where it has passed.</summary>
    private static TimeSpan TimeLeft(DateTimeOffset ends, DateTimeOffset now) =>
        ends > now ? ends - now : TimeSpan.Zero;

    private static FulfilmentDecision Enter(
        OrderFulfilment order,
        FulfilmentStage stage,
        DateTimeOffset now,
        params FulfilmentEffect[] effects) =>
        Take(order with { Stage = stage, StageEnteredAt = now }, effects);

    private static FulfilmentDecision Take(OrderFulfilment order, params FulfilmentEffect[] effects) =>
        new(FulfilmentAnswer.Taken, order, effects);

    private static FulfilmentDecision Ignore(OrderFulfilment order) => new(FulfilmentAnswer.Ignored, order, []);

    private static FulfilmentDecision Refuse(OrderFulfilment order) => new(FulfilmentAnswer.Refused, order, []);
}
