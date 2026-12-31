using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using MassTransit;
using Microsoft.Extensions.Options;
using static Ordering.Infrastructure.Messaging.Endpoints;

namespace Ordering.Infrastructure.Messaging;

/// <summary>§9.6's order fulfilment saga; the diagram there is this machine's specification.</summary>
/// <remarks>Commands are sent, never published, so exactly one owning service executes them (§9.6).</remarks>
public sealed class OrderFulfilmentSaga : MassTransitStateMachine<OrderFulfilmentState>
{
    /// <summary>How long §9.6 waits for Inventory to answer <c>ReserveStock</c>.</summary>
    public static readonly TimeSpan StockTimeoutDelay = TimeSpan.FromMinutes(5);

    /// <summary>How long §9.6 waits for Payments' verdict; longer than stock, because a PSP retry is normal.</summary>
    public static readonly TimeSpan PaymentTimeoutDelay = TimeSpan.FromMinutes(15);

    /// <summary>How long §9.6 waits for Payments to end an attempt; ADR-413 has it a quarter of an hour late.</summary>
    public static readonly TimeSpan PaymentEndTimeoutDelay = TimeSpan.FromMinutes(15);

    /// <summary>How long §9.6 waits for this service's own <c>ConfirmOrder</c> to be acknowledged.</summary>
    public static readonly TimeSpan ConfirmationTimeoutDelay = TimeSpan.FromMinutes(10);

    /// <summary>How long §9.6 waits for a <c>ReleaseStock</c> it sent while compensating.</summary>
    public static readonly TimeSpan ReleaseTimeoutDelay = TimeSpan.FromMinutes(10);

    /// <summary>How long §9.6 waits for despatch once confirmed: days, because the far end is a warehouse.</summary>
    public static readonly TimeSpan DespatchTimeoutDelay = TimeSpan.FromDays(3);

    // §9.6's states exactly; Cancelled and Shipped are outcomes, deleted by SetCompletedWhenFinalized().
    public State AwaitingStock { get; private set; } = null!;
    public State AwaitingPayment { get; private set; } = null!;
    public State EndingPayment { get; private set; } = null!;
    public State AwaitingPrice { get; private set; } = null!;
    public State AwaitingConfirmation { get; private set; } = null!;
    public State Confirmed { get; private set; } = null!;
    public State Compensating { get; private set; } = null!;

    public Event<OrderPlaced> OrderPlaced { get; private set; } = null!;

    public Event<StockReserved> StockReserved { get; private set; } = null!;
    public Event<StockReservationFailed> StockReservationFailed { get; private set; } = null!;
    public Event<PaymentAuthorised> PaymentAuthorised { get; private set; } = null!;
    public Event<PaymentDeclined> PaymentDeclined { get; private set; } = null!;
    public Event<StockReleased> StockReleased { get; private set; } = null!;
    public Event<ShipmentDispatched> ShipmentDispatched { get; private set; } = null!;

    // Ordering's own event (§3.2); binding it on a live queue ships consumer-first (ADR-026, §15.5).
    public Event<OrderCancelled> OrderCancelled { get; private set; } = null!;

    // The acknowledgement AwaitingConfirmation waits for, at no contract cost (§9.6). An old replica handed an
    // instance in AwaitingConfirmation throws UnknownStateException, which draining or a clean cutover closes (§15.5).
    public Event<OrderConfirmed> OrderConfirmed { get; private set; } = null!;

    // The order's answers to CheckHeldPrices; only the order knows its prices.
    public Event<OrderPriceHoldExtended> OrderPriceHoldExtended { get; private set; } = null!;
    public Event<OrderPricesMoved> OrderPricesMoved { get; private set; } = null!;

    // Payments' word that nothing of an attempt is held, the only thing another attempt may follow (ADR-413).
    public Event<PaymentAttemptEnded> PaymentAttemptEnded { get; private set; } = null!;

    // The order's answers to RepriceOrder: a price its customer has to accept, or the one it now has.
    public Event<OrderPriceProposed> OrderPriceProposed { get; private set; } = null!;
    public Event<OrderRepriced> OrderRepriced { get; private set; } = null!;

    // One schedule per wait (§9.6).
    public Schedule<OrderFulfilmentState, StockReservationExpired> StockTimeout { get; private set; } = null!;
    public Schedule<OrderFulfilmentState, PaymentAuthorisationExpired> PaymentTimeout { get; private set; } = null!;
    public Schedule<OrderFulfilmentState, PaymentEndExpired> PaymentEndTimeout { get; private set; } = null!;
    public Schedule<OrderFulfilmentState, PriceWaitExpired> PriceTimeout { get; private set; } = null!;
    public Schedule<OrderFulfilmentState, ConfirmationExpired> ConfirmationTimeout { get; private set; } = null!;
    public Schedule<OrderFulfilmentState, DespatchExpired> DespatchTimeout { get; private set; } = null!;
    public Schedule<OrderFulfilmentState, StockReleaseExpired> ReleaseTimeout { get; private set; } = null!;

    private static readonly TimeSpan ShortestPaymentEndWait = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _clock;

    private readonly TimeSpan _paymentTimeoutDelay;

    private readonly TimeSpan _paymentEndTimeoutDelay;

    /// <summary>The saga on §9.6's own delays, which every test and the diagram's reader assume.</summary>
    public OrderFulfilmentSaga()
        : this(Options.Create(new OrderFulfilmentTimeouts()), TimeProvider.System)
    {
    }

    /// <summary>The saga on the delays configuration bound, each defaulting to the constant above.</summary>
    public OrderFulfilmentSaga(IOptions<OrderFulfilmentTimeouts> timeouts, TimeProvider clock)
    {
        OrderFulfilmentTimeouts delays = timeouts.Value;
        _clock = clock;
        _paymentTimeoutDelay = delays.PaymentTimeoutDelay;
        _paymentEndTimeoutDelay = delays.PaymentEndTimeoutDelay;
        InstanceState(x => x.CurrentState);

        // Every entry to a state, the first included, stamps it, so the read can say how long an order has sat in
        // one (§9.6). Final is stamped too, on an instance SetCompletedWhenFinalized is about to delete.
        BeforeEnterAny(entering => entering.Then(ctx => ctx.Saga.StateEnteredAt = clock.GetUtcNow()));

        // No catch-all: an event with no transition in its state faults, and every legitimate arrival is written
        // out with an Ignore or a recording branch (§9.6).

        // Correlated on the order, which is also what §9.3's mapper sets CorrelationId to.
        Event(() => OrderPlaced, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => StockReserved, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => StockReservationFailed, x => x.CorrelateById(m => m.Message.OrderId));

        // The one event whose missing instance always faults: Payments produces it, so it is never an echo (§9.6).
        Event(
            () => PaymentAuthorised,
            x =>
            {
                x.CorrelateById(m => m.Message.OrderId);
                x.OnMissingInstance(m => m.Fault());
            });

        Event(() => PaymentDeclined, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => StockReleased, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => OrderConfirmed, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => OrderPriceHoldExtended, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => OrderPricesMoved, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => PaymentAttemptEnded, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => OrderPriceProposed, x => x.CorrelateById(m => m.Message.OrderId));
        Event(() => OrderRepriced, x => x.CorrelateById(m => m.Message.OrderId));

        // Applied with no instance: two timeouts end the saga of an order that may yet be despatched (ADR-401).
        Event(
            () => ShipmentDispatched,
            x =>
            {
                x.CorrelateById(m => m.Message.OrderId);
                x.OnMissingInstance(m => m.ExecuteAsync(NoInstanceForDespatch));
            });

        // Discarded with no instance only for the arrivals NoInstanceForCancellation allows, faulted otherwise (§9.6).
        Event(
            () => OrderCancelled,
            x =>
            {
                x.CorrelateById(m => m.Message.OrderId);
                x.OnMissingInstance(m => m.ExecuteAsync(NoInstanceForCancellation));
            });

        Schedule(
            () => StockTimeout,
            x => x.StockTimeoutTokenId,
            s =>
            {
                s.Delay = delays.StockTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        Schedule(
            () => PaymentTimeout,
            x => x.PaymentTimeoutTokenId,
            s =>
            {
                s.Delay = delays.PaymentTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        Schedule(
            () => PaymentEndTimeout,
            x => x.PaymentEndTimeoutTokenId,
            s =>
            {
                s.Delay = delays.PaymentEndTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        // Its length is the order's own, so each arming says how long; this delay is the backstop's.
        Schedule(
            () => PriceTimeout,
            x => x.PriceTimeoutTokenId,
            s =>
            {
                s.Delay = delays.PaymentTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        // The wait on a confirmation has this service at its far end. §9.4's dispatcher backoff, not §9.8's retry
        // ladder, decides it, and it is deliberately not long enough to outlast that backoff: an outbox stuck for
        // §13.6's abandoned-row alert escalates as not_confirmed rather than being waited through. It escalates
        // rather than compensating, because §3.2 gives Ordering no refund command.
        Schedule(
            () => ConfirmationTimeout,
            x => x.ConfirmationTimeoutTokenId,
            s =>
            {
                s.Delay = delays.ConfirmationTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        // No automatic compensation remains, so the timeout escalates to a human (§9.6).
        Schedule(
            () => DespatchTimeout,
            x => x.DespatchTimeoutTokenId,
            s =>
            {
                s.Delay = delays.DespatchTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        Schedule(
            () => ReleaseTimeout,
            x => x.ReleaseTimeoutTokenId,
            s =>
            {
                s.Delay = delays.ReleaseTimeoutDelay;
                s.Received = e => e.CorrelateById(m => m.Message.OrderId);
            });

        Initially(
            When(OrderPlaced)
                .Then(ctx =>
                {
                    ctx.Saga.OrderId = ctx.Message.OrderId;
                    ctx.Saga.Total = ctx.Message.TotalAmount;
                    ctx.Saga.AuthorisationAmount = ctx.Message.AuthorisationAmount;
                    ctx.Saga.Currency = ctx.Message.Currency;
                    ctx.Saga.StartedAt = ctx.Message.OccurredAt;
                    ctx.Saga.PriceHeldUntil = ctx.Message.PriceHeldUntil;
                    ctx.Saga.PriceLimit = ctx.Message.PriceLimit;
                })
                .Schedule(StockTimeout, ctx => new StockReservationExpired(ctx.Saga.OrderId))
                // Send, not Publish — these are commands with one owner.
                // Mapped, not forwarded: ReserveStock owns its line type, so
                // versioning OrderPlaced does not version Inventory's command.
                .Send(
                    InventoryQueue,
                    ctx => new ReserveStock(
                        ctx.Saga.OrderId,
                        [
                            .. ctx.Message.Lines.Select(l =>
                                new StockLine(l.ProductId, l.Quantity) { LocationId = l.LocationId })
                        ]))
                .TransitionTo(AwaitingStock));

        During(
            AwaitingStock,
            // Withheld once a cancellation is observed (§9.6); StockTimeout stays armed to bound the wait for it.
            When(StockReserved)
                .If(
                    ctx => !ctx.Saga.CancellationObserved,
                    proceed => ArmPaymentWait(
                        proceed
                            .Unschedule(StockTimeout)
                            // Recorded where the obligation is incurred (ADR-025).
                            .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = true)
                            // No subject travels (ADR-028): Payments derives the payer from its own record of the
                            // order. The authorisation amount, not the total, so a line packed within its tolerance
                            // is held (ADR-315).
                            .Send(
                                PaymentsQueue,
                                ctx => Authorise(ctx.Saga)),
                        saga => saga.PriceHeldUntil)
                        .TransitionTo(AwaitingPayment)),

            When(StockReservationFailed)
                .Unschedule(StockTimeout)
                .Send(
                    OrderingQueue,
                    ctx => new CancelOrder(ctx.Saga.OrderId, CancelReasons.OutOfStock))
                .Finalize(),

            When(StockTimeout.Received)
                .Send(
                    OrderingQueue,
                    ctx => new CancelOrder(ctx.Saga.OrderId, CancelReasons.StockTimeout))
                .Finalize(),

            // Compensates rather than finalising, so the release keeps its timeout (§9.6).
            When(OrderCancelled)
                .Unschedule(StockTimeout)
                // The event's reason, not a literal (§9.6).
                .Then(ctx => ctx.Saga.CancelReason = ctx.Message.Reason)
                .Send(InventoryQueue, ctx => new ReleaseStock(ctx.Saga.OrderId))
                .Schedule(ReleaseTimeout, ctx => new StockReleaseExpired(ctx.Saga.OrderId))
                .TransitionTo(Compensating),

            // Inventory's release beating this saga's own OrderCancelled; recorded so StockReserved withholds (§9.6).
            When(StockReleased)
                .Then(ctx => ctx.Saga.CancellationObserved = true));

        // An attempt that is being ended may have been paid first, and a verdict then means what it always did.
        During(
            AwaitingPayment,
            EndingPayment,
            // Sends ConfirmOrder; Confirmed is entered on the aggregate's own OrderConfirmed (§9.6).
            When(PaymentAuthorised)
                .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                // After an observed cancellation it escalates and stays (§9.6), and leaves the state's timer armed to
                // bound an instance whose OrderCancelled never arrives.
                .IfElse(
                    ctx => ctx.Saga.CancellationObserved,
                    observed => observed
                        .Send(
                            OrderingQueue,
                            ctx => new FlagOrderForReview(
                                ctx.Saga.OrderId,
                                ReviewReasons.PaymentAuthorisedDuringCompensation)),
                    proceed => proceed
                        .Unschedule(PaymentTimeout)
                        .Unschedule(PaymentEndTimeout)
                        .Send(
                            OrderingQueue,
                            ctx => new ConfirmOrder(ctx.Saga.OrderId, ctx.Message.Reference)
                            {
                                HeldAmount = ctx.Message.Amount
                            })
                        .Schedule(ConfirmationTimeout, ctx => new ConfirmationExpired(ctx.Saga.OrderId))
                        .TransitionTo(AwaitingConfirmation)),

            When(PaymentDeclined)
                .Unschedule(PaymentTimeout)
                .Unschedule(PaymentEndTimeout)
                .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                // Recorded on entry: by the time Compensating's shared exits run, the triggering event is gone.
                .Then(ctx => ctx.Saga.CancelReason = CancelReasons.PaymentDeclined)
                .Send(InventoryQueue, ctx => new ReleaseStock(ctx.Saga.OrderId))
                .Schedule(ReleaseTimeout, ctx => new StockReleaseExpired(ctx.Saga.OrderId))
                .TransitionTo(Compensating),

            // Leaves PaymentTimeout armed: Payments still owes a verdict, and Compensating receives the expiry (§9.6).
            // A held price's timer may have most of an hour to run, so that wait is armed again at its usual length.
            When(OrderCancelled)
                .Unschedule(PaymentEndTimeout)
                .Then(ctx => ctx.Saga.CancelReason = ctx.Message.Reason)
                .Send(InventoryQueue, ctx => new ReleaseStock(ctx.Saga.OrderId))
                .Schedule(ReleaseTimeout, ctx => new StockReleaseExpired(ctx.Saga.OrderId))
                .If(ctx => ctx.Saga.PriceHeldUntil is not null, held => ArmPaymentWait(held, UsualWaitEnd))
                .TransitionTo(Compensating),

            // The early release again (§9.6); recorded so PaymentAuthorised escalates rather than confirms.
            When(StockReleased)
                .Then(ctx => ctx.Saga.CancellationObserved = true));

        During(
            AwaitingPayment,
            // A held price's end asks the order whether the price still stands; the next expiry bounds the answer,
            // and ends the wait where none came (§9.6). One branch, since a filter on a second When would read what
            // the first had written.
            When(PaymentTimeout.Received)
                .If(
                    IsArmedWait,
                    expired => expired.IfElse(
                        ctx => ctx.Saga is
                        {
                            PriceHeldUntil: not null,
                            PriceCheckPending: false,
                            CancellationObserved: false
                        },
                        ended => ArmPaymentWait(
                            ended
                                .Then(ctx => ctx.Saga.PriceCheckPending = true)
                                .Send(
                                    OrderingQueue,
                                    ctx => new CheckHeldPrices(ctx.Saga.OrderId, ctx.Saga.PaymentAttempt)),
                            PriceCheckEnd),
                        PaymentTimedOut)),

            // The price stands, so the wait moves on. Payments acknowledges a request it already has, and the
            // customer who is paying notices nothing (ADR-425).
            When(OrderPriceHoldExtended)
                .If(
                    ctx => !ctx.Saga.CancellationObserved &&
                        ctx.Message.Attempt == ctx.Saga.PaymentAttempt &&
                        ctx.Message.PriceHeldUntil > ctx.Saga.PriceHeldUntil,
                    extended => ArmPaymentWait(
                        extended
                            .Then(ctx =>
                            {
                                ctx.Saga.PriceHeldUntil = ctx.Message.PriceHeldUntil;
                                ctx.Saga.PriceCheckPending = false;
                            })
                            .Send(
                                PaymentsQueue,
                                ctx => Authorise(ctx.Saga) with { Attempt = ctx.Saga.PaymentAttempt }),
                        saga => saga.PriceHeldUntil)),

            // The price of the payment under way is no longer the shop's, so Payments is asked to end it. The verdict
            // stays owed: the customer may have paid first.
            When(OrderPricesMoved)
                .If(
                    ctx => ctx.Saga.PriceCheckPending && ctx.Message.Attempt == ctx.Saga.PaymentAttempt,
                    moved => moved.IfElse(
                        ctx => ctx.Saga.CancellationObserved,
                        PaymentTimedOut,
                        proceed => ArmPaymentEndWait(
                            proceed
                                .Unschedule(PaymentTimeout)
                                .Then(ctx => ctx.Saga.PriceCheckPending = false)
                                .Send(
                                    PaymentsQueue,
                                    ctx => new EndPaymentAttempt(ctx.Saga.OrderId, ctx.Saga.PaymentAttempt)))
                            .TransitionTo(EndingPayment))),

            // Inventory answers a ReserveStock it is handed twice again, under a new message id the inbox cannot know.
            Ignore(StockReserved),

            // What the attempt before this one was told, delivered again, and the timers it left.
            Ignore(PaymentAttemptEnded),
            Ignore(OrderPriceProposed),
            Ignore(OrderRepriced),
            Ignore(PaymentEndTimeout.Received),
            Ignore(PriceTimeout.Received));

        During(
            EndingPayment,
            // The only event a new price follows: until it, the attempt may still take the customer's money (ADR-413).
            // One branch, since a filter on a second When would read what the first had written.
            When(PaymentAttemptEnded)
                .If(
                    ctx => ctx.Message.Attempt == ctx.Saga.PaymentAttempt,
                    ended => ended
                        .Unschedule(PaymentEndTimeout)
                        .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                        .IfElse(
                            ctx => ctx.Saga.CancellationObserved,
                            EndedUnpaid,
                            proceed => ArmPriceWait(
                                proceed.Send(
                                    OrderingQueue,
                                    ctx => new RepriceOrder(ctx.Saga.OrderId, ctx.Saga.PaymentAttempt + 1)),
                                saga => saga.PriceLimit)
                                .TransitionTo(AwaitingPrice))),

            // Payments did not say in time, so its verdict stays owed and the order ends as an unpaid one does.
            When(PaymentEndTimeout.Received)
                .If(
                    ctx => ctx.Message.ArmedFor == ctx.Saga.PaymentEndWaitEndsAt,
                    PaymentTimedOut),

            // The reservation answered again, the comparison's answers delivered again, and the hold's own timer.
            Ignore(StockReserved),
            Ignore(OrderPriceHoldExtended),
            Ignore(OrderPricesMoved),
            Ignore(OrderPriceProposed),
            Ignore(OrderRepriced),
            Ignore(PaymentTimeout.Received),
            Ignore(PriceTimeout.Received));

        // No payment is under way here, so a verdict has no row and faults: it is money nobody can account for.
        During(
            AwaitingPrice,
            // The customer has until then to answer. Nothing moves the wait once the order was told it is over.
            When(OrderPriceProposed)
                .If(
                    ctx => !ctx.Saga.PriceCheckPending && ctx.Message.Attempt == ctx.Saga.PaymentAttempt + 1,
                    proposed => proposed
                        .Then(ctx => ctx.Saga.PriceWaitEndsAt = ctx.Message.ExpiresAt)
                        .Schedule(
                            PriceTimeout,
                            ctx => new PriceWaitExpired(ctx.Saga.OrderId) { ArmedFor = ctx.Saga.PriceWaitEndsAt },
                            ctx => TimeLeft(ctx.Message.ExpiresAt))),

            When(OrderRepriced)
                .If(
                    ctx => ctx.Message.Attempt == ctx.Saga.PaymentAttempt + 1,
                    repriced => repriced
                        .Unschedule(PriceTimeout)
                        .IfElse(
                            ctx => ctx.Saga.CancellationObserved,
                            EndedUnpaid,
                            proceed => ArmPaymentWait(
                                proceed
                                    .Then(ctx =>
                                    {
                                        ctx.Saga.Total = ctx.Message.TotalAmount;
                                        ctx.Saga.AuthorisationAmount = ctx.Message.AuthorisationAmount;
                                        ctx.Saga.PaymentAttempt = ctx.Message.Attempt;
                                        ctx.Saga.PriceHeldUntil = ctx.Message.PriceHeldUntil;
                                        ctx.Saga.PriceCheckPending = false;
                                        ctx.Saga.PaymentVerdictOutstanding = true;
                                    })
                                    .Send(
                                        PaymentsQueue,
                                        ctx => Authorise(ctx.Saga) with { Attempt = ctx.Saga.PaymentAttempt }),
                                saga => saga.PriceHeldUntil)
                                .TransitionTo(AwaitingPayment))),

            // The order closes its own question, as it may just have been answered. One more wait bounds its word, and
            // is not cut to the limit, which has usually passed.
            When(PriceTimeout.Received)
                .If(
                    ctx => ctx.Message.ArmedFor == ctx.Saga.PriceWaitEndsAt,
                    expired => expired.IfElse(
                        ctx => ctx.Saga.PriceCheckPending || ctx.Saga.CancellationObserved,
                        EndedUnpaid,
                        ended => ArmPriceWait(
                            ended
                                .Then(ctx => ctx.Saga.PriceCheckPending = true)
                                .Send(
                                    OrderingQueue,
                                    ctx => new ExpirePriceWait(ctx.Saga.OrderId, ctx.Saga.PaymentAttempt)),
                            _ => _clock.GetUtcNow() + _paymentTimeoutDelay))),

            // The customer's, or the order's own at the end of the question. Nothing is held: only the stock is owed.
            When(OrderCancelled)
                .Unschedule(PriceTimeout)
                .Then(ctx => ctx.Saga.CancelReason = ctx.Message.Reason)
                .Send(InventoryQueue, ctx => new ReleaseStock(ctx.Saga.OrderId))
                .Schedule(ReleaseTimeout, ctx => new StockReleaseExpired(ctx.Saga.OrderId))
                .TransitionTo(Compensating),

            // The early release again (§9.6); recorded so no attempt starts for a cancelled order.
            When(StockReleased)
                .Then(ctx => ctx.Saga.CancellationObserved = true),

            // The reservation answered again, the attempt that ended delivered again, and the timers it left.
            Ignore(StockReserved),
            Ignore(OrderPriceHoldExtended),
            Ignore(OrderPricesMoved),
            Ignore(PaymentAttemptEnded),
            Ignore(PaymentTimeout.Received),
            Ignore(PaymentEndTimeout.Received));

        // ConfirmOrder is in flight and nothing downstream knows yet (§9.6).
        During(
            AwaitingConfirmation,
            // The first moment a despatch can be expected, so DespatchTimeout is armed here. An observed
            // cancellation still transitions, raising its row (§9.6).
            Acknowledged(When(OrderConfirmed)),

            // No escalation here: Payments voids off OrderCancelled itself (§9.6).
            When(OrderCancelled)
                .Unschedule(ConfirmationTimeout)
                .Then(ctx => ctx.Saga.CancelReason = ctx.Message.Reason)
                .Send(InventoryQueue, ctx => new ReleaseStock(ctx.Saga.OrderId))
                .Schedule(ReleaseTimeout, ctx => new StockReleaseExpired(ctx.Saga.OrderId))
                .TransitionTo(Compensating),

            // Out of moves with the card authorised, which wants a person (§9.6).
            When(ConfirmationTimeout.Received)
                .Send(
                    OrderingQueue,
                    ctx => new FlagOrderForReview(ctx.Saga.OrderId, ReviewReasons.NotConfirmed))
                .Finalize(),

            // Shipping can beat this saga to the acknowledgement (§3.2), and a despatch proves the confirmation
            // committed. Sent even after an observed cancellation: the aggregate owns the answer (§5.4).
            When(ShipmentDispatched)
                .Unschedule(ConfirmationTimeout)
                .Send(
                    OrderingQueue,
                    ctx => new MarkOrderShipped(ctx.Saga.OrderId, ctx.Message.TrackingNumber))
                .If(
                    ctx => ctx.Saga.CancellationObserved,
                    cancelled => cancelled
                        .Send(
                            OrderingQueue,
                            ctx => new FlagOrderForReview(
                                ctx.Saga.OrderId,
                                ReviewReasons.CancelledAfterConfirmation)))
                .Finalize(),

            // The reservation answered again.
            Ignore(StockReserved),

            // A payment authorised while the prices were compared went on at the held one; the answer is late. The
            // rest are an earlier attempt's, delivered again.
            Ignore(OrderPriceHoldExtended),
            Ignore(OrderPricesMoved),
            Ignore(PaymentAttemptEnded),
            Ignore(OrderPriceProposed),
            Ignore(OrderRepriced),

            // The early release again (§9.6); recorded because ShipmentDispatched finalises here.
            When(StockReleased)
                .Then(ctx => ctx.Saga.CancellationObserved = true));

        During(
            Confirmed,
            // As AwaitingConfirmation's despatch branch: an observed cancellation gets its row before the Finalize.
            When(ShipmentDispatched)
                .Unschedule(DespatchTimeout)
                .Send(
                    OrderingQueue,
                    ctx => new MarkOrderShipped(ctx.Saga.OrderId, ctx.Message.TrackingNumber))
                .If(
                    ctx => ctx.Saga.CancellationObserved,
                    cancelled => cancelled
                        .Send(
                            OrderingQueue,
                            ctx => new FlagOrderForReview(
                                ctx.Saga.OrderId,
                                ReviewReasons.CancelledAfterConfirmation)))
                .Finalize(),

            When(DespatchTimeout.Received)
                // Escalation, not compensation: a human now owns the order.
                .Send(
                    OrderingQueue,
                    ctx => new FlagOrderForReview(ctx.Saga.OrderId, ReviewReasons.NotDespatched))
                .Finalize(),

            // Escalates without ReleaseStock, since a despatch may be moving (§9.6, ADR-029). Finalize, not the
            // no-op Unschedule, keeps the queued DespatchExpired harmless (ADR-021).
            When(OrderCancelled)
                .Unschedule(DespatchTimeout)
                .Send(
                    OrderingQueue,
                    ctx => new FlagOrderForReview(
                        ctx.Saga.OrderId,
                        ReviewReasons.CancelledAfterConfirmation))
                .Finalize(),

            // A second OrderConfirmed is §9.5's unrecorded redelivery or a rollout's copy, absorbed here only (§9.6).
            Ignore(OrderConfirmed),

            // AwaitingConfirmation's late answers, later still.
            Ignore(StockReserved),
            Ignore(OrderPriceHoldExtended),
            Ignore(OrderPricesMoved),
            Ignore(PaymentAttemptEnded),
            Ignore(OrderPriceProposed),
            Ignore(OrderRepriced),

            // The early release; this state sends no release, so nothing here rests on ADR-024 (§9.6). Recorded
            // because ShipmentDispatched finalises here and its row needs the flag.
            When(StockReleased)
                .Then(ctx => ctx.Saga.CancellationObserved = true));

        During(
            Compensating,
            // Two halves are owed, and every exit asks about the other before finalising (ADR-025).
            When(StockReleased)
                .Unschedule(ReleaseTimeout)
                .Then(ctx => ctx.Saga.StockReleaseSettled = true)
                // The reason recorded on entry, not a literal: this transition
                // is reached from a decline and from a timeout alike.
                .Send(
                    OrderingQueue,
                    ctx => new CancelOrder(ctx.Saga.OrderId, ctx.Saga.CancelReason))
                // The order is cancelled either way — that command goes now
                // and does not wait on Payments. What waits is the instance.
                .If(
                    ctx => !ctx.Saga.PaymentVerdictOutstanding,
                    settled => settled.Finalize()),

            When(ReleaseTimeout.Received)
                // Cancelled regardless; the stranded reservation is Inventory's to resolve, so it is escalated.
                .Then(ctx => ctx.Saga.StockReleaseSettled = true)
                .Send(
                    OrderingQueue,
                    ctx => new CancelOrder(ctx.Saga.OrderId, ctx.Saga.CancelReason))
                .Send(
                    OrderingQueue,
                    ctx => new FlagOrderForReview(ctx.Saga.OrderId, ReviewReasons.StockNotReleased))
                // Settled means come to rest, not succeeded (§9.6).
                .If(
                    ctx => !ctx.Saga.PaymentVerdictOutstanding,
                    settled => settled.Finalize()),

            // Money after the cancellation: owed a row, not a pager, since §3.2 gives Ordering no refund command.
            When(PaymentAuthorised)
                .Unschedule(PaymentTimeout)
                .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                .Send(
                    OrderingQueue,
                    ctx => new FlagOrderForReview(
                        ctx.Saga.OrderId,
                        ReviewReasons.PaymentAuthorisedDuringCompensation))
                .If(
                    ctx => ctx.Saga.StockReleaseSettled,
                    settled => settled.Finalize()),

            // Proves AwaitingConfirmation cancelled on a false premise: Confirmed's code, the instance kept (§9.6).
            ConfirmedTooLate(When(OrderConfirmed)),

            // The parcel of that order left. The order is cancelled and raises the review itself (ADR-437), and the
            // stock is still owed, so the instance stays.
            When(ShipmentDispatched)
                .Send(
                    OrderingQueue,
                    ctx => new MarkOrderShipped(ctx.Saga.OrderId, ctx.Message.TrackingNumber)),

            // A cancellation is already the outcome, and Order.Cancel is idempotent.
            Ignore(OrderCancelled),

            // Absorbed on ADR-024's contract: Inventory refuses a reserve that follows the release it answered.
            Ignore(StockReserved),
            Ignore(StockReservationFailed),

            // The wait the prices were compared or changed for is over, and so are its timers.
            Ignore(OrderPriceHoldExtended),
            Ignore(OrderPricesMoved),
            Ignore(OrderPriceProposed),
            Ignore(OrderRepriced),
            Ignore(PaymentEndTimeout.Received),
            Ignore(PriceTimeout.Received),

            // Payments' answer after the wait for it ended, or after a cancellation overtook it: as good as a decline.
            // An earlier attempt's says nothing of the one that is owed.
            When(PaymentAttemptEnded)
                .If(
                    ctx => ctx.Message.Attempt == ctx.Saga.PaymentAttempt,
                    ended => ended
                        .Unschedule(PaymentTimeout)
                        .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                        .If(
                            ctx => ctx.Saga.StockReleaseSettled,
                            settled => settled.Finalize())),

            // A decline discharges the obligation, so it is recorded rather than ignored; no money moved, so no row.
            When(PaymentDeclined)
                .Unschedule(PaymentTimeout)
                .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                .If(
                    ctx => ctx.Saga.StockReleaseSettled,
                    settled => settled.Finalize()),

            // The one exit that ends the wait without an answer, and raises no row: an authorisation abandoned on a
            // cancelled order is the ordinary case, and one landing after finalisation faults (§9.6).
            When(PaymentTimeout.Received)
                .If(
                    IsArmedWait,
                    ended => ended
                        .Then(ctx => ctx.Saga.PaymentVerdictOutstanding = false)
                        .If(
                            ctx => ctx.Saga.StockReleaseSettled,
                            settled => settled.Finalize())));

        SetCompletedWhenFinalized();
    }

    /// <summary>Arms the payment timer for an instant, or for its configured delay where there is none.</summary>
    /// <remarks>Stored and carried alike, since the timer armed before this one still arrives (ADR-021).</remarks>
    private EventActivityBinder<OrderFulfilmentState, T> ArmPaymentWait<T>(
        EventActivityBinder<OrderFulfilmentState, T> binder,
        Func<OrderFulfilmentState, DateTimeOffset?> endsAt)
        where T : class =>
        binder
            .Then(ctx => ctx.Saga.PaymentWaitEndsAt = endsAt(ctx.Saga))
            .Schedule(
                PaymentTimeout,
                ctx => new PaymentAuthorisationExpired(ctx.Saga.OrderId) { ArmedFor = ctx.Saga.PaymentWaitEndsAt },
                ctx => ctx.Saga.PaymentWaitEndsAt is { } ends ? TimeLeft(ends) : _paymentTimeoutDelay);

    /// <summary>Arms the wait for Payments to end the attempt.</summary>
    private EventActivityBinder<OrderFulfilmentState, T> ArmPaymentEndWait<T>(
        EventActivityBinder<OrderFulfilmentState, T> binder)
        where T : class =>
        binder
            .Then(ctx => ctx.Saga.PaymentEndWaitEndsAt = PaymentEndWaitEnd(ctx.Saga))
            .Schedule(
                PaymentEndTimeout,
                ctx => new PaymentEndExpired(ctx.Saga.OrderId) { ArmedFor = ctx.Saga.PaymentEndWaitEndsAt },
                ctx => TimeLeft(ctx.Saga.PaymentEndWaitEndsAt!.Value));

    /// <summary>Arms the wait for the order's new price.</summary>
    private EventActivityBinder<OrderFulfilmentState, T> ArmPriceWait<T>(
        EventActivityBinder<OrderFulfilmentState, T> binder,
        Func<OrderFulfilmentState, DateTimeOffset?> endsAt)
        where T : class =>
        binder
            .Then(ctx => ctx.Saga.PriceWaitEndsAt = endsAt(ctx.Saga))
            .Schedule(
                PriceTimeout,
                ctx => new PriceWaitExpired(ctx.Saga.OrderId) { ArmedFor = ctx.Saga.PriceWaitEndsAt },
                ctx => ctx.Saga.PriceWaitEndsAt is { } ends ? TimeLeft(ends) : _paymentTimeoutDelay);

    /// <summary>What is left to an instant, and nothing where it has passed.</summary>
    private TimeSpan TimeLeft(DateTimeOffset ends)
    {
        TimeSpan left = ends - _clock.GetUtcNow();

        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>When a wait of the configured length ends; null where the order's price is held to no time.</summary>
    private DateTimeOffset? UsualWaitEnd(OrderFulfilmentState saga) =>
        saga.PriceHeldUntil is null ? null : _clock.GetUtcNow() + _paymentTimeoutDelay;

    /// <summary>When the wait for an answer about the price ends, never past the order's limit.</summary>
    private DateTimeOffset? PriceCheckEnd(OrderFulfilmentState saga)
    {
        DateTimeOffset usual = _clock.GetUtcNow() + _paymentTimeoutDelay;

        return saga.PriceLimit < usual ? saga.PriceLimit : usual;
    }

    /// <summary>When the wait for the attempt's end is over: by the order's limit, and never under a minute, which
    /// Payments needs to ask the provider.</summary>
    private DateTimeOffset PaymentEndWaitEnd(OrderFulfilmentState saga)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset usual = now + _paymentEndTimeoutDelay;
        DateTimeOffset shortest = now + ShortestPaymentEndWait;
        DateTimeOffset limit = saga.PriceLimit > shortest ? saga.PriceLimit.Value : shortest;

        return limit < usual ? limit : usual;
    }

    private static AuthorisePayment Authorise(OrderFulfilmentState saga) =>
        new(saga.OrderId, saga.AuthorisationAmount ?? saga.Total, saga.Currency);

    /// <summary>Whether an expiry is the wait's own, and not one armed before it (§9.6).</summary>
    private static bool IsArmedWait(BehaviorContext<OrderFulfilmentState, PaymentAuthorisationExpired> context) =>
        context.Message.ArmedFor is null || context.Message.ArmedFor == context.Saga.PaymentWaitEndsAt;

    /// <summary>The payment wait ending with no verdict.</summary>
    /// <remarks>A decline's compensation, not its reason: a silent PSP is not a declined customer (§13.3). The
    /// obligation stays set and the wait is armed once more, bounding the hold (§9.6, ADR-025).</remarks>
    private EventActivityBinder<OrderFulfilmentState, T> PaymentTimedOut<T>(
        EventActivityBinder<OrderFulfilmentState, T> expired)
        where T : class =>
        ArmPaymentWait(
            Unpaid(expired),
            UsualWaitEnd)
            .TransitionTo(Compensating);

    /// <summary>An unpaid order ending while no attempt is under way, so only the stock is waited for.</summary>
    private EventActivityBinder<OrderFulfilmentState, T> EndedUnpaid<T>(
        EventActivityBinder<OrderFulfilmentState, T> ended)
        where T : class =>
        Unpaid(ended).TransitionTo(Compensating);

    private EventActivityBinder<OrderFulfilmentState, T> Unpaid<T>(
        EventActivityBinder<OrderFulfilmentState, T> unpaid)
        where T : class =>
        unpaid
            .Then(ctx => ctx.Saga.CancelReason = CancelReasons.PaymentTimeout)
            .Send(InventoryQueue, ctx => new ReleaseStock(ctx.Saga.OrderId))
            .Schedule(ReleaseTimeout, ctx => new StockReleaseExpired(ctx.Saga.OrderId));

    /// <summary>AwaitingConfirmation's answer to the acknowledgement, in either version of it.</summary>
    private EventActivityBinder<OrderFulfilmentState, T> Acknowledged<T>(
        EventActivityBinder<OrderFulfilmentState, T> confirmed)
        where T : class =>
        confirmed
            .Unschedule(ConfirmationTimeout)
            .If(
                ctx => ctx.Saga.CancellationObserved,
                cancelled => cancelled
                    .Send(
                        OrderingQueue,
                        ctx => new FlagOrderForReview(
                            ctx.Saga.OrderId,
                            ReviewReasons.CancelledAfterConfirmation)))
            .Schedule(DespatchTimeout, ctx => new DespatchExpired(ctx.Saga.OrderId))
            .TransitionTo(Confirmed);

    /// <summary>Compensating's answer to it, in either version.</summary>
    private static EventActivityBinder<OrderFulfilmentState, T> ConfirmedTooLate<T>(
        EventActivityBinder<OrderFulfilmentState, T> confirmed)
        where T : class =>
        confirmed
            .Send(
                OrderingQueue,
                ctx => new FlagOrderForReview(
                    ctx.Saga.OrderId,
                    ReviewReasons.CancelledAfterConfirmation));

    /// <summary>Sends what the instance would have sent, and leaves the order's own state to accept or refuse
    /// it.</summary>
    /// <remarks>Through the context, so the send is staged in the endpoint's outbox (ADR-032).</remarks>
    private static Task NoInstanceForDespatch(ConsumeContext<ShipmentDispatched> context) =>
        context.Send(
            OrderingQueue,
            new MarkOrderShipped(context.Message.OrderId, context.Message.TrackingNumber));

    /// <summary>Returns for the two arrivals this service can account for and throws for every other.</summary>
    /// <remarks>Throws what <c>Fault()</c> would, so the error queue reads as for PaymentAuthorised (§9.6).</remarks>
    private static Task NoInstanceForCancellation(ConsumeContext<OrderCancelled> context)
    {
        // Allow-list: absent is V1's permanent tolerance (§9.2), and workflow is this service's own echo, or a
        // picking service's word on an order whose saga has already raised its row (ADR-394).
        if (context.Message.Origin is null or CancelOrigins.Workflow)
            return Task.CompletedTask;

        throw new SagaException(
            $"An OrderCancelled with origin '{context.Message.Origin}' correlated to no saga instance.",
            typeof(OrderFulfilmentState),
            typeof(OrderCancelled),
            context.Message.OrderId);
    }
}
