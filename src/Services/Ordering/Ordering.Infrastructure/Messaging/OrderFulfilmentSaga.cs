using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using MassTransit;
using MassTransit.SagaStateMachine;
using Microsoft.Extensions.Options;
using Ordering.Application.Fulfilment;
using static Ordering.Infrastructure.Messaging.Endpoints;

namespace Ordering.Infrastructure.Messaging;

/// <summary>§9.6's order fulfilment saga on MassTransit: which row an event is for, and the bus that carries out what
/// <see cref="OrderFulfilmentDecisions"/> decides about it (ADR-442).</summary>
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

    private readonly TimeProvider _clock;

    private readonly OrderFulfilmentDecisions _decisions;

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
        _decisions = new OrderFulfilmentDecisions(
            new FulfilmentDelays(
                Stock: delays.StockTimeoutDelay,
                Payment: delays.PaymentTimeoutDelay,
                PaymentEnd: delays.PaymentEndTimeoutDelay,
                Confirmation: delays.ConfirmationTimeoutDelay,
                Release: delays.ReleaseTimeoutDelay,
                Despatch: delays.DespatchTimeoutDelay));
        InstanceState(x => x.CurrentState);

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

        Initially(Decided(OrderPlaced));

        // Every event in every state, so the decisions alone say what a state ignores and what it refuses.
        During(
            [
                AwaitingStock,
                AwaitingPayment,
                EndingPayment,
                AwaitingPrice,
                AwaitingConfirmation,
                Confirmed,
                Compensating
            ],
            Decided(OrderPlaced),
            Decided(StockReserved),
            Decided(StockReservationFailed),
            Decided(PaymentAuthorised),
            Decided(PaymentDeclined),
            Decided(StockReleased),
            Decided(ShipmentDispatched),
            Decided(OrderCancelled),
            Decided(OrderConfirmed),
            Decided(OrderPriceHoldExtended),
            Decided(OrderPricesMoved),
            Decided(PaymentAttemptEnded),
            Decided(OrderPriceProposed),
            Decided(OrderRepriced),
            RanOut(StockTimeout, _ => new TimerRanOut(FulfilmentTimer.Stock)),
            RanOut(PaymentTimeout, expired => new TimerRanOut(FulfilmentTimer.Payment, expired.ArmedFor)),
            RanOut(PaymentEndTimeout, expired => new TimerRanOut(FulfilmentTimer.PaymentEnd, expired.ArmedFor)),
            RanOut(PriceTimeout, expired => new TimerRanOut(FulfilmentTimer.Price, expired.ArmedFor)),
            RanOut(ConfirmationTimeout, _ => new TimerRanOut(FulfilmentTimer.Confirmation)),
            RanOut(DespatchTimeout, _ => new TimerRanOut(FulfilmentTimer.Despatch)),
            RanOut(ReleaseTimeout, _ => new TimerRanOut(FulfilmentTimer.Release)));

        SetCompletedWhenFinalized();
    }

    private EventActivityBinder<OrderFulfilmentState, T> Decided<T>(Event<T> received)
        where T : class =>
        When(received).ThenAsync(ctx => DecideAsync(ctx, ctx.Message));

    private EventActivityBinder<OrderFulfilmentState, T> RanOut<T>(
        Schedule<OrderFulfilmentState, T> schedule,
        Func<T, TimerRanOut> ranOut)
        where T : class =>
        When(schedule.Received).ThenAsync(ctx => DecideAsync(ctx, ranOut(ctx.Message)));

    private async Task DecideAsync(BehaviorContext<OrderFulfilmentState> context, object happened)
    {
        FulfilmentDecision decision = _decisions.Decide(context.Saga.Read(), happened, _clock.GetUtcNow());

        // What MassTransit throws for an event a state has no branch for, so the error queue reads the same (§9.6).
        if (decision.Answer is FulfilmentAnswer.Refused)
        {
            throw new UnhandledEventException(
                ((StateMachine)this).Name,
                context.Event.Name,
                context.Saga.CurrentState);
        }

        if (decision.Answer is FulfilmentAnswer.Ignored)
            return;

        context.Saga.Write(decision.Order);

        foreach (FulfilmentEffect effect in decision.Effects)
            await CarryOutAsync(context, effect);

        string next = decision.Effects.Any(effect => effect is Finish) ? Final.Name : $"{decision.Order.Stage}";
        if (next != context.Saga.CurrentState)
            await context.TransitionToState(GetState(next));
    }

    private Task CarryOutAsync(BehaviorContext<OrderFulfilmentState> context, FulfilmentEffect effect) =>
        effect switch
        {
            SendCommand send => SendAsync(context, send),
            ArmTimer arm => ArmAsync(context, arm),
            DisarmTimer disarm => new UnscheduleActivity<OrderFulfilmentState>(ScheduleOf(disarm.Timer))
                .Execute(context, Behavior.Empty<OrderFulfilmentState>()),
            Finish => Task.CompletedTask,
            _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "Nothing carries this out.")
        };

    private static async Task SendAsync(BehaviorContext<OrderFulfilmentState> context, SendCommand send)
    {
        ISendEndpoint endpoint = await context.GetSendEndpoint(
            send.To switch
            {
                FulfilmentService.Inventory => InventoryQueue,
                FulfilmentService.Payments => PaymentsQueue,
                FulfilmentService.Ordering => OrderingQueue,
                _ => throw new ArgumentOutOfRangeException(nameof(send), send.To, "No such service.")
            });

        await endpoint.Send(send.Command, context.CancellationToken);
    }

    private Task ArmAsync(BehaviorContext<OrderFulfilmentState> context, ArmTimer arm)
    {
        Guid orderId = context.Saga.OrderId;

        return arm.Timer switch
        {
            FulfilmentTimer.Stock => ArmAsync(context, arm, new StockReservationExpired(orderId)),
            FulfilmentTimer.Payment =>
                ArmAsync(context, arm, new PaymentAuthorisationExpired(orderId) { ArmedFor = arm.ArmedFor }),
            FulfilmentTimer.PaymentEnd =>
                ArmAsync(context, arm, new PaymentEndExpired(orderId) { ArmedFor = arm.ArmedFor }),
            FulfilmentTimer.Price => ArmAsync(context, arm, new PriceWaitExpired(orderId) { ArmedFor = arm.ArmedFor }),
            FulfilmentTimer.Confirmation => ArmAsync(context, arm, new ConfirmationExpired(orderId)),
            FulfilmentTimer.Despatch => ArmAsync(context, arm, new DespatchExpired(orderId)),
            FulfilmentTimer.Release => ArmAsync(context, arm, new StockReleaseExpired(orderId)),
            _ => throw new ArgumentOutOfRangeException(nameof(arm), arm.Timer, "No such timer.")
        };
    }

    private Task ArmAsync<TExpired>(BehaviorContext<OrderFulfilmentState> context, ArmTimer arm, TExpired expired)
        where TExpired : class =>
        new ScheduleActivity<OrderFulfilmentState, TExpired>(
            ScheduleOf(arm.Timer),
            _ => DateTime.UtcNow + arm.Delay,
            MessageFactory<TExpired>.Create(expired))
            .Execute(context, Behavior.Empty<OrderFulfilmentState>());

    private Schedule<OrderFulfilmentState> ScheduleOf(FulfilmentTimer timer) =>
        timer switch
        {
            FulfilmentTimer.Stock => StockTimeout,
            FulfilmentTimer.Payment => PaymentTimeout,
            FulfilmentTimer.PaymentEnd => PaymentEndTimeout,
            FulfilmentTimer.Price => PriceTimeout,
            FulfilmentTimer.Confirmation => ConfirmationTimeout,
            FulfilmentTimer.Despatch => DespatchTimeout,
            FulfilmentTimer.Release => ReleaseTimeout,
            _ => throw new ArgumentOutOfRangeException(nameof(timer), timer, "No such timer.")
        };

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
