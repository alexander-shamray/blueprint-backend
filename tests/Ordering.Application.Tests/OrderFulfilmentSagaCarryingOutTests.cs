using Common.Contracts;
using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using MassTransit;
using MassTransit.Saga;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Fulfilment;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.OrderFulfilmentSagaHarness;

namespace Ordering.Application.Tests;

/// <summary>§9.6's saga carrying decisions out: the row an event is for, the queues, the timers and the end.</summary>
/// <remarks>What is to be done is asked of <see cref="OrderFulfilmentDecisions"/>, whose own answers are not judged
/// here (ADR-442).</remarks>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaCarryingOutTests
{
    private static readonly DateTimeOffset Now = SagaContracts.Occurred.AddHours(1);

    /// <summary>The package turns a delay into a time and back, on the machine's clock.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);

    // Each a length of its own, so a delay or an instant handed to another wait shows.
    private static readonly OrderFulfilmentTimeouts Timeouts = new()
    {
        StockTimeoutDelay = TimeSpan.FromMinutes(3),
        PaymentTimeoutDelay = TimeSpan.FromMinutes(17),
        PaymentEndTimeoutDelay = TimeSpan.FromMinutes(19),
        ConfirmationTimeoutDelay = TimeSpan.FromMinutes(23),
        ReleaseTimeoutDelay = TimeSpan.FromMinutes(29),
        DespatchTimeoutDelay = TimeSpan.FromMinutes(37)
    };

    private static readonly OrderFulfilmentDecisions Decisions = new(
        new FulfilmentDelays(
            Stock: Timeouts.StockTimeoutDelay,
            Payment: Timeouts.PaymentTimeoutDelay,
            PaymentEnd: Timeouts.PaymentEndTimeoutDelay,
            Confirmation: Timeouts.ConfirmationTimeoutDelay,
            Release: Timeouts.ReleaseTimeoutDelay,
            Despatch: Timeouts.DespatchTimeoutDelay));

    public static TheoryData<string> Resting =>
        [.. Enum.GetNames<FulfilmentStage>().Where(name => name is not nameof(FulfilmentStage.Initial))];

    [Theory]
    [MemberData(nameof(Resting))]
    public async Task Whatever_is_decided_about_an_event_is_done_to_its_own_order_and_no_more(string stage)
    {
        await using Run run = await Run.StartAsync();

        foreach (string name in FulfilmentHappenings.All.Keys)
        {
            OrderFulfilment order = RestingIn(Enum.Parse<FulfilmentStage>(stage));
            OrderFulfilmentState row = await run.SeedAsync(order);

            await run.ShouldCarryOutAsync(order, name, TokensOf(row));
        }
    }

    [Fact]
    public async Task A_placed_order_gets_a_row_of_its_own()
    {
        await using Run run = await Run.StartAsync();
        OrderFulfilment order = new() { OrderId = Guid.CreateVersion7(), Stage = FulfilmentStage.Initial };

        await run.ShouldCarryOutAsync(order, "OrderPlaced", Timers.ToDictionary(timer => timer, _ => (Guid?)null));
    }

    [Fact]
    public void The_row_keeps_everything_the_decisions_hold()
    {
        OrderFulfilment held = RestingIn(FulfilmentStage.Compensating) with
        {
            StockReleaseSettled = true,
            CancellationObserved = true,
            PaymentAttempt = 2
        };
        OrderFulfilment unset = new() { OrderId = Guid.Empty, Stage = FulfilmentStage.Initial };
        typeof(OrderFulfilment).GetProperties().ShouldAllBe(
            property => !Equals(property.GetValue(held), property.GetValue(unset)),
            "a member left at its default would be kept by a row that forgot it");

        OrderFulfilmentState row = new() { CurrentState = $"{held.Stage}" };
        row.Write(held);

        row.Read().ShouldBe(held);
    }

    [Fact]
    public async Task Commands_are_sent_and_events_are_published()
    {
        // §9.6's distinction: a command published rather than sent reaches every subscriber of its type.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));

            // The positive first gives the negative a point in time to be false at.
            (await Sent<ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
            (await NotYetPublished<ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Payment_declined_releases_stock_before_cancelling()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));
            (await Sent<ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();

            await Publish(harness, SagaContracts.StockReserved(orderId));
            (await Sent<AuthorisePayment>(harness, m => m.OrderId == orderId)).ShouldBeTrue();

            await Publish(harness, SagaContracts.PaymentDeclined(orderId, "insufficient_funds"));

            (await Sent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();

            // CancelOrder must not go until the release is confirmed.
            (await NotYetSent<CancelOrder>(harness, m => m.OrderId == orderId)).ShouldBeFalse();

            await Publish(harness, SagaContracts.StockReleased(orderId));

            // The reason, not just the send, since a transition that never set it sends null.
            (await Sent<CancelOrder>(harness, m => m.OrderId == orderId && m.Reason == CancelReasons.PaymentDeclined))
                .ShouldBeTrue();
        }
    }

    private static IEnumerable<FulfilmentTimer> Timers => Enum.GetValues<FulfilmentTimer>();

    /// <summary>An order that holds something in every member its stage may read.</summary>
    private static OrderFulfilment RestingIn(FulfilmentStage stage) => FulfilmentHappenings.At(stage) with
    {
        OrderId = Guid.CreateVersion7(),
        StageEnteredAt = SagaContracts.Occurred,
        AuthorisationAmount = 150m,
        PaymentVerdictOutstanding = true,
        PriceHeldUntil = Now.AddMinutes(41),
        PriceLimit = Now.AddMinutes(43),
        PriceCheckPending = true,
        PaymentWaitEndsAt = InstantOf(FulfilmentTimer.Payment),
        PaymentEndWaitEndsAt = InstantOf(FulfilmentTimer.PaymentEnd),
        PriceWaitEndsAt = InstantOf(FulfilmentTimer.Price)
    };

    private static DateTimeOffset? InstantOf(FulfilmentTimer timer) =>
        timer switch
        {
            FulfilmentTimer.Payment => Now.AddMinutes(47),
            FulfilmentTimer.PaymentEnd => Now.AddMinutes(53),
            FulfilmentTimer.Price => Now.AddMinutes(59),
            _ => null
        };

    private static object Expiry(FulfilmentTimer timer, Guid orderId, DateTimeOffset? armedFor) =>
        timer switch
        {
            FulfilmentTimer.Stock => new StockReservationExpired(orderId),
            FulfilmentTimer.Payment => new PaymentAuthorisationExpired(orderId) { ArmedFor = armedFor },
            FulfilmentTimer.PaymentEnd => new PaymentEndExpired(orderId) { ArmedFor = armedFor },
            FulfilmentTimer.Price => new PriceWaitExpired(orderId) { ArmedFor = armedFor },
            FulfilmentTimer.Confirmation => new ConfirmationExpired(orderId),
            FulfilmentTimer.Despatch => new DespatchExpired(orderId),
            FulfilmentTimer.Release => new StockReleaseExpired(orderId),
            _ => throw new ArgumentOutOfRangeException(nameof(timer), timer, "No such timer.")
        };

    private static string QueueOf(FulfilmentService service) =>
        service switch
        {
            FulfilmentService.Inventory => "/inventory-commands",
            FulfilmentService.Payments => "/payments-commands",
            FulfilmentService.Ordering => "/ordering-commands",
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, "No such service.")
        };

    private static Dictionary<FulfilmentTimer, Guid?> TokensOf(OrderFulfilmentState row) => new()
    {
        [FulfilmentTimer.Stock] = row.StockTimeoutTokenId,
        [FulfilmentTimer.Payment] = row.PaymentTimeoutTokenId,
        [FulfilmentTimer.PaymentEnd] = row.PaymentEndTimeoutTokenId,
        [FulfilmentTimer.Price] = row.PriceTimeoutTokenId,
        [FulfilmentTimer.Confirmation] = row.ConfirmationTimeoutTokenId,
        [FulfilmentTimer.Despatch] = row.DespatchTimeoutTokenId,
        [FulfilmentTimer.Release] = row.ReleaseTimeoutTokenId
    };

    /// <summary>One harness, the rows its saga keeps, and what it has sent so far.</summary>
    private sealed class Run(ServiceProvider provider, ITestHarness harness) : IAsyncDisposable
    {
        private readonly IndexedSagaDictionary<OrderFulfilmentState> _rows =
            provider.GetRequiredService<IndexedSagaDictionary<OrderFulfilmentState>>();

        public static async Task<Run> StartAsync()
        {
            (ServiceProvider provider, ITestHarness harness) =
                await StartHarnessAsync(Timeouts, new SteppedClock(Now));

            return new Run(provider, harness);
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();

        /// <summary>Puts an order's row in place, every timer armed, so each expiry reaches the decisions.</summary>
        public async Task<OrderFulfilmentState> SeedAsync(OrderFulfilment order)
        {
            OrderFulfilmentState row = new()
            {
                CorrelationId = order.OrderId,
                CurrentState = $"{order.Stage}",
                StockTimeoutTokenId = Guid.CreateVersion7(),
                PaymentTimeoutTokenId = Guid.CreateVersion7(),
                PaymentEndTimeoutTokenId = Guid.CreateVersion7(),
                PriceTimeoutTokenId = Guid.CreateVersion7(),
                ConfirmationTimeoutTokenId = Guid.CreateVersion7(),
                DespatchTimeoutTokenId = Guid.CreateVersion7(),
                ReleaseTimeoutTokenId = Guid.CreateVersion7()
            };
            row.Write(order);

            await _rows.MarkInUse(TestContext.Current.CancellationToken);
            try
            {
                _rows.Add(new SagaInstance<OrderFulfilmentState>(row));
            }
            finally
            {
                _rows.Release();
            }

            return row;
        }

        public async Task ShouldCarryOutAsync(
            OrderFulfilment order,
            string name,
            Dictionary<FulfilmentTimer, Guid?> tokens)
        {
            object happened = FulfilmentHappenings.Of(order.OrderId)[name];
            object message = happened;
            if (happened is TimerRanOut { Timer: var timer })
            {
                happened = new TimerRanOut(timer, InstantOf(timer));
                message = Expiry(timer, order.OrderId, InstantOf(timer));
                // MassTransit forgets a timer once it has fired.
                tokens[timer] = null;
            }
            else
            {
                CorrelateElsewhere(message);
            }

            FulfilmentDecision decision = Decisions.Decide(order, happened, Now);
            int before = AllSent().Length;

            await OrderFulfilmentSagaHarness.Publish(harness, (dynamic)message);

            Exception? fault = harness.Consumed.Select(_ => true, Spent()).Last().Exception;
            ISentMessage[] sent = AllSent()[before..];

            if (decision.Answer is FulfilmentAnswer.Refused)
            {
                // MassTransit wraps the machine's own refusal, naming the row it was about.
                fault
                    .ShouldBeOfType<NotAcceptedStateMachineException>(name)
                    .InnerException
                    .ShouldBeOfType<UnhandledEventException>(name);
                sent.ShouldBeEmpty(name);
                _rows[order.OrderId].Instance.Read().ShouldBe(order, name);

                return;
            }

            fault.ShouldBeNull(name);
            ShouldBeSent(sent, order.OrderId, decision, tokens, name);

            if (decision.Effects.Any(effect => effect is Finish))
            {
                _rows[order.OrderId].ShouldBeNull(name);

                return;
            }

            OrderFulfilmentState row = _rows[order.OrderId].Instance;
            row.Read().ShouldBe(decision.Order, name);
            TokensOf(row).ShouldBe(tokens, ignoreOrder: true, name);
        }

        /// <summary>Leaves <c>OrderId</c> the only member that names the row.</summary>
        /// <remarks>MassTransit falls back on the envelope's <c>CorrelationId</c>, which §9.3 gives the same value.
        /// </remarks>
        private static void CorrelateElsewhere(object message) =>
            message
                .GetType()
                .GetProperty(nameof(IIntegrationEvent.CorrelationId))
                .ShouldNotBeNull()
                .SetValue(message, Guid.CreateVersion7());

        /// <summary>Holds the sends to the effects one for one, and moves the tokens as they say.</summary>
        private static void ShouldBeSent(
            ISentMessage[] sent,
            Guid orderId,
            FulfilmentDecision decision,
            Dictionary<FulfilmentTimer, Guid?> tokens,
            string name)
        {
            Queue<ISentMessage> left = new(sent);

            foreach (FulfilmentEffect effect in decision.Effects)
            {
                switch (effect)
                {
                    case SendCommand send:
                        ISentMessage command = left.Dequeue();
                        command.MessageObject.ShouldBeEquivalentTo(send.Command, name);
                        command.Context.DestinationAddress
                            .ShouldNotBeNull()
                            .AbsolutePath
                            .ShouldBe(QueueOf(send.To), name);
                        break;
                    case ArmTimer arm:
                        ISentMessage expiry = left.Dequeue();
                        expiry.MessageObject.ShouldBe(Expiry(arm.Timer, orderId, arm.ArmedFor), name);
                        expiry.Context.Delay.ShouldNotBeNull(name).ShouldBe(arm.Delay, Slack, name);
                        tokens[arm.Timer] =
                            expiry.Context.Headers.Get<Guid>(MessageHeaders.SchedulingTokenId).ShouldNotBeNull(name);
                        break;
                    case DisarmTimer disarm:
                        tokens[disarm.Timer] = null;
                        break;
                }
            }

            left.ShouldBeEmpty(name);
        }

        private ISentMessage[] AllSent() => [.. harness.Sent.Select(_ => true, Spent())];
    }
}
