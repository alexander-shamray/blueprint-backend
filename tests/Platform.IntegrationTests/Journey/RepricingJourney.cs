using System.Globalization;
using System.Net;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Rendering;
using Ordering.Application.Tests;
using Ordering.Infrastructure.Messaging;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ReconcilePayment;
using Payments.Domain.Intents;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using WireMock.Logging;
using WireMock.RequestBuilders;
using Xunit;
using static Platform.IntegrationTests.Journey.JourneyAssertions;
using PaymentOrderId = Payments.Domain.Orders.OrderId;
using Response = WireMock.ResponseBuilders.Response;

namespace Platform.IntegrationTests.Journey;

/// <summary>An order whose price changed while its customer was paying, followed to its end (§9.6).</summary>
/// <remarks>
/// The first attempt waits on the customer, as only an unpaid one can be ended. Each scenario closes on
/// <see cref="SettledAsync"/>: one live payment at a time, and nothing moved by a second delivery.
/// </remarks>
[Collection(nameof(JourneyCollection))]
public sealed class RepricingJourney(FirstJurisdictionWorld world)
{
    /// <summary>A price whose minor units end in 03, for which the simulator wants the customer (§14.1).</summary>
    private const decimal Held = 10.03m;

    private const decimal Raised = 12.90m;
    private const decimal RaisedAgain = 13.90m;
    private const decimal Lowered = 8.90m;
    private const int Stocked = 10;

    private static readonly TimeSpan Settling = TimeSpan.FromSeconds(3);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Covers("AwaitingPayment", "OrderPricesMoved")]
    [Covers("EndingPayment", "PaymentAttemptEnded")]
    [Covers("AwaitingPrice", "OrderPriceProposed")]
    [Covers("AwaitingPrice", "OrderRepriced")]
    public async Task A_price_that_rose_is_paid_once_its_customer_agrees_and_the_first_payment_is_released()
    {
        using IDisposable prices = world.HoldsPrices();
        using IDisposable parcels = world.CarrierHoldsParcels();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await MoveAsync(order, Raised);
        await AnswerAsync(order, await ProposalAsync(order), "accept");
        await PaidAsync(trace);

        await HoldsAsync(order, Raised, "0:Cancelled:10.03", "-1:Authorised:12.90");
        VoidsOf(order).ShouldBe([Reference(order)], "the first payment was released, and nothing else");
        await world.AssertNoticesAsync(
            order,
            Sent(TemplateKeys.OrderPlaced),
            Sent(TemplateKeys.OrderPriceProposed),
            Sent(TemplateKeys.OrderConfirmed));
        await SettledAsync(order, trace);
    }

    [Fact]
    public async Task A_price_that_fell_is_applied_without_a_question()
    {
        using IDisposable prices = world.HoldsPrices();
        using IDisposable parcels = world.CarrierHoldsParcels();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await MoveAsync(order, Lowered);
        await PaidAsync(trace);

        await HoldsAsync(order, Lowered, "0:Cancelled:10.03", "-1:Authorised:8.90");
        (await ProposalsAsync(order)).ShouldBeEmpty("a lower price asks nothing of the customer");
        await world.AssertNoticesAsync(
            order,
            Sent(TemplateKeys.OrderPlaced),
            Sent(TemplateKeys.OrderPriceLowered),
            Sent(TemplateKeys.OrderConfirmed));
        await SettledAsync(order, trace);
    }

    [Fact]
    public async Task A_price_its_customer_refuses_cancels_the_order_with_nothing_held()
    {
        using IDisposable prices = world.HoldsPrices();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await MoveAsync(order, Raised);
        await AnswerAsync(order, await ProposalAsync(order), "decline");

        await CancelledForAsync(order, trace, CancelReasons.PriceDeclined, asked: true);
        await SettledAsync(order, trace);
    }

    [Fact]
    [Covers("AwaitingPrice", "PriceTimeout.Received")]
    public async Task A_price_its_customer_never_answers_cancels_the_order_with_nothing_held()
    {
        using IDisposable prices = world.HoldsPrices();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await MoveAsync(order, Raised);
        await ProposalAsync(order);
        await world.ExpireAsync(
            new PriceWaitExpired(order.Id) { ArmedFor = await world.WaitEndAsync(order, "PriceWaitEndsAt") });

        await CancelledForAsync(order, trace, CancelReasons.PriceUnanswered, asked: true);
        await SettledAsync(order, trace);
    }

    [Fact]
    public async Task A_customer_who_had_paid_before_Payments_heard_of_it_keeps_the_held_price()
    {
        using IDisposable prices = world.HoldsPrices();
        using IDisposable parcels = world.CarrierHoldsParcels();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        // The bank has the customer's yes, and no notification has said so.
        await ProviderReadsAsync(order, "authorised");
        await MoveAsync(order, Raised);
        await PaidAsync(trace);

        await KeptTheHeldPriceAsync(order);
        await SettledAsync(order, trace);
    }

    [Fact]
    [Covers("EndingPayment", "PaymentAuthorised")]
    public async Task A_payment_taken_as_its_end_is_asked_for_keeps_the_held_price()
    {
        // Payments has the money and has not yet said so: the price moves into that silence.
        using IDisposable prices = world.HoldsPrices();
        using IDisposable parcels = world.CarrierHoldsParcels();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);
        using IDisposable paymentsHeld = await world.OutboxOf(JourneyWorld.Payments).HoldAsync(Ct);
        await NotifyAsync(order, "authorised");

        await MoveAsync(order, Raised);
        await trace.UntilAsync(
            s => s is { SagaState: "EndingPayment", PaymentStatus: "Authorised" },
            Deadlines.Legs(4),
            "the saga waiting for an end that will not come");
        paymentsHeld.Dispose();
        await PaidAsync(trace);

        await KeptTheHeldPriceAsync(order);
        await SettledAsync(order, trace);
    }

    [Fact]
    public async Task Money_for_an_ended_attempt_goes_back_and_the_order_is_none_the_wiser()
    {
        using IDisposable prices = world.HoldsPrices();
        using IDisposable parcels = world.CarrierHoldsParcels();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);
        await MoveAsync(order, Lowered);
        await PaidAsync(trace);

        await ProviderReadsAsync(order, "captured");
        await NotifyAsync(order, "captured");
        (await ReconcileFirstAsync(order)).ShouldBe(ReconciliationOutcomes.Returned);
        await RepublishedAsync(order, again: false);

        world.Provider.LogEntries
            .Count(e => e.RequestMessage?.Path == $"/v2/payments/{Reference(order)}/refunds")
            .ShouldBe(1, "the money for the first attempt went back once");
        Guid returned = await ReturnedMessageAsync(order);
        await Convergence.UntilAsync(
            () => world.AnyAsync(
                JourneyWorld.Bff,
                "SELECT 1 FROM bff.InboxMessages WHERE MessageId = @p0",
                returned),
            Deadlines.Legs(2),
            "the BFF told of the return");
        (await world.AnyAsync(JourneyWorld.Bff, "SELECT 1 FROM bff.OrderRefunds WHERE OrderId = @p0", order.Id))
            .ShouldBeFalse("the buyer's order was paid once and nothing of it was refunded");
        (await world.AnyAsync(
            JourneyWorld.Bff,
            "SELECT 1 FROM bff.Orders WHERE OrderId = @p0 AND RefundedAmount IS NOT NULL",
            order.Id)).ShouldBeFalse();
        (await world.ReviewsAsync(order)).ShouldBeEmpty("the order is alive, so there is nothing for a person");
        await HoldsAsync(order, Lowered, "0:Cancelled:10.03", "-1:Authorised:8.90");
        await SettledAsync(order, trace);
    }

    [Fact]
    public async Task A_price_that_moves_again_while_its_customer_thinks_is_not_the_one_they_pay()
    {
        using IDisposable prices = world.HoldsPrices();
        using IDisposable parcels = world.CarrierHoldsParcels();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await MoveAsync(order, Raised);
        Guid proposal = await ProposalAsync(order);
        await world.ChangePriceAsync(order.Product, RaisedAgain);
        await AnswerAsync(order, proposal, "accept");
        await PaidAsync(trace);

        await HoldsAsync(order, Raised, "0:Cancelled:10.03", "-1:Authorised:12.90");
        await SettledAsync(order, trace);
    }

    [Fact]
    [Covers("EndingPayment", "OrderCancelled")]
    [Covers("Compensating", "PaymentAttemptEnded")]
    public async Task Cancelling_while_the_attempt_is_ending_waits_only_for_that_end()
    {
        using IDisposable prices = world.HoldsPrices();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);
        using IDisposable paymentsHeld = await world.OutboxOf(JourneyWorld.Payments).HoldAsync(Ct);
        await MoveAsync(order, Raised);
        await trace.UntilAsync(
            s => s is { SagaState: "EndingPayment", PaymentStatus: "Cancelled" },
            Deadlines.Legs(4),
            "the attempt ended and Payments silent");

        (await world.CancelAsync(order)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await trace.UntilAsync(
            s => s is { OrderStatus: "Cancelled", SagaState: "Compensating", Reserved: 0 },
            Deadlines.Legs(3),
            "the order cancelled and the stock released, the saga still owed the end");
        paymentsHeld.Dispose();

        await CancelledForAsync(order, trace, CancelReasons.CustomerRequest, asked: false);
        await SettledAsync(order, trace);
    }

    [Fact]
    [Covers("AwaitingPrice", "OrderCancelled")]
    public async Task Cancelling_while_deciding_on_a_price_waits_for_no_payment()
    {
        using IDisposable prices = world.HoldsPrices();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);
        await MoveAsync(order, Raised);
        await ProposalAsync(order);

        (await world.CancelAsync(order)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await CancelledForAsync(order, trace, CancelReasons.CustomerRequest, asked: true);
        await SettledAsync(order, trace);
    }

    [Fact]
    [Covers("EndingPayment", "PaymentEndTimeout.Received")]
    public async Task An_end_Payments_never_reports_cancels_the_order_as_a_lapsed_payment()
    {
        using IDisposable prices = world.HoldsPrices();
        JourneyOrder order = await WaitingOnItsCustomerAsync();
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);
        using IDisposable paymentsHeld = await world.OutboxOf(JourneyWorld.Payments).HoldAsync(Ct);
        await MoveAsync(order, Raised);
        await trace.UntilAsync(
            s => s is { SagaState: "EndingPayment", PaymentStatus: "Cancelled" },
            Deadlines.Legs(4),
            "the attempt ended and Payments silent");

        await world.ExpireAsync(
            new PaymentEndExpired(order.Id) { ArmedFor = await world.WaitEndAsync(order, "PaymentEndWaitEndsAt") });
        await trace.UntilAsync(
            s => s is { OrderStatus: "Cancelled", SagaState: "Compensating", Reserved: 0 },
            Deadlines.Compensated,
            "the order cancelled and the stock released, the saga still owed the end");
        paymentsHeld.Dispose();

        await CancelledForAsync(order, trace, CancelReasons.PaymentTimeout, asked: false);
        await SettledAsync(order, trace);
    }

    /// <summary>An order at the held price whose payment is with its customer, its reference recorded.</summary>
    private async Task<JourneyOrder> WaitingOnItsCustomerAsync()
    {
        Guid product = await world.PublishProductAsync(Held);
        await world.StockAsync(product, Stocked);
        JourneyOrder order = await world.PlaceAsync(product, 1, Held);

        await Convergence.UntilAsync(
            async () => await world.AnyAsync(
                    JourneyWorld.Payments,
                    "SELECT 1 FROM payments.PaymentIntents " +
                    "WHERE OrderId = @p0 AND Status = 'Pending' AND Reference = @p1",
                    order.Id,
                    Reference(order)) &&
                (await world.SnapshotAsync(order)).SagaState == "AwaitingPayment",
            Deadlines.Legs(6),
            "the payment pending on its customer");

        return order;
    }

    /// <summary>The simulator's reference for the first attempt, which it makes of the key.</summary>
    private static string Reference(JourneyOrder order) => $"psp_03_start:{order.Id}";

    /// <summary>The product's price changed, and the hold's deadline reached.</summary>
    private async Task MoveAsync(JourneyOrder order, decimal price)
    {
        await world.ChangePriceAsync(order.Product, price);
        await world.ExpireAsync(
            new PaymentAuthorisationExpired(order.Id)
            {
                ArmedFor = await world.WaitEndAsync(order, "PaymentWaitEndsAt")
            });
    }

    private Task<IReadOnlyList<string>> ProposalsAsync(JourneyOrder order) =>
        world.ColumnAsync(
            JourneyWorld.Ordering,
            "SELECT CONCAT(Id, ':', State) FROM ordering.OrderPriceProposals WHERE OrderId = @p0",
            order.Id);

    /// <summary>The one question put to the customer, once the saga waits for it and the notice has gone.</summary>
    private async Task<Guid> ProposalAsync(JourneyOrder order)
    {
        await Convergence.UntilAsync(
            async () => await world.AnyAsync(
                    JourneyWorld.Ordering,
                    """
                    SELECT 1
                    FROM ordering.OrderFulfilmentStates s
                    INNER JOIN ordering.OrderPriceProposals p
                        ON p.OrderId = s.CorrelationId
                    WHERE s.CorrelationId = @p0
                        AND s.CurrentState = 'AwaitingPrice'
                        AND p.State = 'Open'
                        AND p.ExpiresAt = s.PriceWaitEndsAt
                    """,
                    order.Id) &&
                (await world.NoticesAsync(order)).Contains(Sent(TemplateKeys.OrderPriceProposed)),
            Deadlines.Legs(8) + Deadlines.Notified,
            "the new price put to the customer");

        return Guid.Parse((await ProposalsAsync(order)).Single().Split(':')[0]);
    }

    private async Task AnswerAsync(JourneyOrder order, Guid proposal, string answer)
    {
        using HttpClient ordering = JourneyWorld.ClientFor(world.OrderingHost, order.Customer, "orders:write");
        using HttpResponseMessage answered = await ordering.PostAsync(
            $"/v1/orders/{order.Id}/price-proposals/{proposal}/{answer}",
            content: null,
            Ct);

        answered.IsSuccessStatusCode.ShouldBeTrue($"{answer}: {await answered.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>The order paid, packed and booked, its parcel uncollected, so it rests there.</summary>
    private static Task PaidAsync(OrderTrace trace) =>
        trace.UntilAsync(
            s => s is
            {
                SagaState: "Confirmed",
                OrderStatus: "Packed",
                PaymentStatus: "Authorised",
                ShipmentStatus: "Booked"
            },
            Deadlines.Legs(8) + Deadlines.Confirmed + Deadlines.Dispatched,
            "the order paid and confirmed");

    /// <summary>The order costs <paramref name="total"/> to its buyer, and its payments are exactly these.</summary>
    private async Task HoldsAsync(JourneyOrder order, decimal total, params string[] intents)
    {
        (await IntentsAsync(order)).ShouldBe(intents);
        await Convergence.UntilAsync(
            async () => await world.ScalarAsync<decimal>(
                JourneyWorld.Bff,
                "SELECT TotalAmount FROM bff.Orders WHERE OrderId = @p0",
                order.Id) == total,
            Deadlines.Legs(2),
            $"the buyer shown {total.ToString(CultureInfo.InvariantCulture)}");
    }

    private async Task KeptTheHeldPriceAsync(JourneyOrder order)
    {
        await HoldsAsync(order, Held, "0:Authorised:10.03");
        VoidsOf(order).ShouldBeEmpty("the payment taken is the payment kept");
        (await ProposalsAsync(order)).ShouldBeEmpty("a customer who has paid is asked nothing");
        await world.AssertNoticesAsync(
            order,
            Sent(TemplateKeys.OrderPlaced),
            Sent(TemplateKeys.OrderConfirmed));
    }

    /// <summary>The order cancelled for <paramref name="reason"/>, its stock back and no payment left.</summary>
    private async Task CancelledForAsync(JourneyOrder order, OrderTrace trace, string reason, bool asked)
    {
        await trace.UntilAsync(
            s => Cancelled(s) && s is { Reserved: 0, PaymentStatus: "Cancelled" },
            Deadlines.Compensated,
            "the order cancelled, the stock released and the saga finished");

        trace.Latest!.Available.ShouldBe(Stocked);
        (await IntentsAsync(order)).ShouldBe(["0:Cancelled:10.03"], "no second payment was started");
        VoidsOf(order).ShouldBe([Reference(order)]);
        (await world.RefundsAsync(order)).ShouldBe(0, "nothing was held, so nothing moved back");
        (await world.ReviewsAsync(order)).ShouldBeEmpty();
        await world.AssertNoticesAsync(
            order,
            [
                Sent(TemplateKeys.OrderPlaced),
                .. asked ? [Sent(TemplateKeys.OrderPriceProposed)] : Array.Empty<string>(),
                Sent(TemplateKeys.OrderCancelled)
            ]);
        await world.AssertToldWhyAsync(order, reason);
    }

    /// <summary>The provider answering a read of the first attempt with what the customer has done since.</summary>
    private async Task ProviderReadsAsync(JourneyOrder order, string status)
    {
        long minor = (long)(Held * 100);
        long captured = status == "captured" ? minor : 0;

        world.Provider
            .Given(Request.Create().WithPath($"/v2/payments/{Reference(order)}").UsingGet())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody(
                        $$"""
                        {"reference":"{{Reference(order)}}","status":"{{status}}","authorisedMinor":{{minor}},
                        "capturedMinor":{{captured}},"currency":"{{await CurrencyAsync(order)}}","refunds":[]}
                        """));
    }

    /// <summary>The provider's notification that the first attempt came to <paramref name="kind"/>.</summary>
    private async Task NotifyAsync(JourneyOrder order, string kind)
    {
        using HttpClient provider = world.PaymentsHost.CreateClient();
        using HttpRequestMessage request = NotificationSigner.Request(
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret,
            NotificationSigner.Body(
                $"evt_{order.Id:N}",
                Reference(order),
                kind,
                amountMinor: (long)(Held * 100),
                currency: await CurrencyAsync(order)));
        using HttpResponseMessage answer = await provider.SendAsync(request, Ct);

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // The deployment's own currency, which a jurisdiction chooses and the provider must repeat.
    private Task<string> CurrencyAsync(JourneyOrder order) =>
        world.ScalarAsync<string>(
            JourneyWorld.Payments,
            "SELECT Currency FROM payments.PaymentIntents WHERE OrderId = @p0 AND Sequence = 0",
            order.Id);

    /// <summary>The check the notification made due, for this payment alone: the loop's claim is its own suite's
    /// (ADR-252), and a pass would take every other scenario's too.</summary>
    private async Task<string> ReconcileFirstAsync(JourneyOrder order)
    {
        await using AsyncServiceScope scope = world.PaymentsHost.Services.CreateAsyncScope();
        Guid refundKey = await world.ScalarAsync<Guid>(
            JourneyWorld.Payments,
            "SELECT RefundIdKey FROM payments.PaymentIntents WHERE OrderId = @p0 AND Sequence = 0",
            order.Id);
        string? ended = await world.ScalarAsync<string?>(
            JourneyWorld.Payments,
            "SELECT DeclineReason FROM payments.PaymentIntents WHERE OrderId = @p0 AND Sequence = 0",
            order.Id);

        Result<string> outcome = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(
                new ReconcilePaymentCommand(
                    new PaymentIntentId(new PaymentOrderId(order.Id), 0),
                    PaymentsApiFactory.Channel,
                    Reference(order),
                    Held,
                    await CurrencyAsync(order),
                    Closing: false,
                    refundKey,
                    ended),
                Ct);

        outcome.IsSuccess.ShouldBeTrue();

        return outcome.Value;
    }

    /// <summary>Nothing was live beside another payment, and every message delivered again changes nothing.</summary>
    private async Task SettledAsync(JourneyOrder order, OrderTrace trace)
    {
        string before = await RestedAsync(order);

        // The same messages, which the inbox knows, and the saga's commands as new ones, which it does not.
        await RepublishedAsync(order, again: true);
        await SentAgainAsync(order);
        await RepublishedAsync(order, again: false);

        for (DateTimeOffset until = DateTimeOffset.UtcNow + Settling; DateTimeOffset.UtcNow < until;)
        {
            (await StateAsync(order)).ShouldBe(before, "a message delivered twice changes nothing");
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }

        AssertOneLivePaymentAtATime(order);
        trace.ShouldHaveBeenLegal();
        await world.AssertNothingDeadLetteredAsync();
    }

    /// <summary>The order once its events are taken and its notices sent, which no other wait covers.</summary>
    private async Task<string> RestedAsync(JourneyOrder order)
    {
        await RepublishedAsync(order, again: false);
        string rested = string.Empty;
        await Convergence.UntilAsync(
            async () =>
            {
                string seen = await StateAsync(order);
                await Task.Delay(TimeSpan.FromSeconds(1), Ct);
                rested = await StateAsync(order);

                return rested == seen && !rested.Contains(":Pending", StringComparison.Ordinal);
            },
            Deadlines.Legs(4),
            "the order at rest in every service");

        return rested;
    }

    /// <summary>The order in every service, its payments and what the provider was asked under each key.</summary>
    private async Task<string> StateAsync(JourneyOrder order)
    {
        OrderSnapshot now = await world.SnapshotAsync(order);
        IReadOnlyList<string> saga = await world.ColumnAsync(
            JourneyWorld.Ordering,
            "SELECT PaymentAttempt FROM ordering.OrderFulfilmentStates WHERE CorrelationId = @p0",
            order.Id);

        return string.Join(
            Environment.NewLine,
            [
                now.ToString(),
                "attempt " + string.Join(",", saga),
                "payments " + string.Join(",", await IntentsAsync(order)),
                "proposals " + string.Join(",", await ProposalsAsync(order)),
                "refunds " + await world.RefundsAsync(order),
                "reviews " + string.Join(",", await world.ReviewsAsync(order)),
                "notices " + string.Join(",", (await world.NoticesAsync(order)).Order(StringComparer.Ordinal)),
                "provider " + string.Join(
                    ",",
                    CallsFor(order)
                        .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
                        .Distinct(StringComparer.Ordinal))
            ]);
    }

    private Task<IReadOnlyList<string>> IntentsAsync(JourneyOrder order) =>
        world.ColumnAsync(
            JourneyWorld.Payments,
            "SELECT CONCAT(Sequence, ':', Status, ':', CAST(Amount AS decimal(18, 2))) " +
            "FROM payments.PaymentIntents WHERE OrderId = @p0 ORDER BY Sequence DESC",
            order.Id);

    /// <summary>The id of the message that says the first attempt's money went back.</summary>
    private Task<Guid> ReturnedMessageAsync(JourneyOrder order) =>
        world.ScalarAsync<Guid>(
            JourneyWorld.Payments,
            "SELECT MessageId FROM payments.OutboxMessages " +
            "WHERE CorrelationId = @p0 AND MessageType LIKE '%PaymentRefunded%'",
            order.Id);

    /// <summary>Every event about the order published, for a second time where <paramref name="again"/>.</summary>
    private async Task RepublishedAsync(JourneyOrder order, bool again)
    {
        foreach (string service in (string[])[JourneyWorld.Ordering, JourneyWorld.Payments, JourneyWorld.Inventory])
        {
            string outbox = $"{service.ToLowerInvariant()}.OutboxMessages";

            if (again)
            {
                (await world.ScalarAsync<int>(
                    service,
                    $"UPDATE {outbox} SET ProcessedAt = NULL, Attempts = 0, LockedUntil = NULL " +
                    "WHERE CorrelationId = @p0 AND Lane = 'Broker'; SELECT @@ROWCOUNT",
                    order.Id)).ShouldBeGreaterThan(0, $"{service} published something about the order");
            }

            await Convergence.UntilAsync(
                async () => !await world.AnyAsync(
                    service,
                    $"SELECT 1 FROM {outbox} WHERE CorrelationId = @p0 AND ProcessedAt IS NULL",
                    order.Id),
                Deadlines.Legs(2),
                $"{service}'s outbox drained");
        }
    }

    /// <summary>The saga's commands sent again under ids of their own, and handled.</summary>
    private async Task SentAgainAsync(JourneyOrder order)
    {
        string currency = await CurrencyAsync(order);
        List<Guid> toPayments =
        [
            await SendAsync(Endpoints.PaymentsQueue, new AuthorisePayment(order.Id, Held, currency)),
            await SendAsync(Endpoints.PaymentsQueue, new EndPaymentAttempt(order.Id, 1))
        ];
        List<Guid> toOrdering =
        [
            await SendAsync(Endpoints.OrderingQueue, new CheckHeldPrices(order.Id, 1)),
            await SendAsync(Endpoints.OrderingQueue, new RepriceOrder(order.Id, 2)),
            await SendAsync(Endpoints.OrderingQueue, new ExpirePriceWait(order.Id, 2))
        ];

        await HandledAsync(JourneyWorld.Payments, toPayments);
        await HandledAsync(JourneyWorld.Ordering, toOrdering);
    }

    private async Task<Guid> SendAsync<T>(Uri queue, T command)
        where T : class
    {
        Guid id = Guid.CreateVersion7();
        ISendEndpoint endpoint = await world.OrderingHost.Services
            .GetRequiredService<IBus>()
            .GetSendEndpoint(queue);
        await endpoint.Send(command, c => c.MessageId = id, Ct);

        return id;
    }

    private async Task HandledAsync(string service, IEnumerable<Guid> messages)
    {
        foreach (Guid message in messages)
        {
            await Convergence.UntilAsync(
                () => world.AnyAsync(
                    service,
                    $"SELECT 1 FROM {service.ToLowerInvariant()}.InboxMessages WHERE MessageId = @p0",
                    message),
                Deadlines.Legs(2),
                $"{service} handling a command sent again");
        }
    }

    /// <summary>Every call that opens or undoes a payment of the order, in the order the provider took them.</summary>
    private IEnumerable<ILogEntry> CallsFor(JourneyOrder order) =>
        world.Provider.LogEntries.Where(e =>
            e.RequestMessage is { Method: "POST" } request &&
            (request.Path.Contains(order.Id.ToString("D"), StringComparison.Ordinal) ||
                request.Body?.Contains(order.Customer.ToString("D"), StringComparison.Ordinal) == true));

    private List<string> VoidsOf(JourneyOrder order) =>
    [
        .. CallsFor(order)
            .Where(e => e.RequestMessage!.Path.EndsWith("/void", StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Path.Split('/')[3])
            .Distinct(StringComparer.Ordinal)
    ];

    /// <summary>Read off the provider's own log: a payment opened lives until it is voided.</summary>
    private void AssertOneLivePaymentAtATime(JourneyOrder order)
    {
        HashSet<string> live = [];
        int opened = 0;

        foreach (ILogEntry call in CallsFor(order))
        {
            string path = call.RequestMessage!.Path;

            if (path.EndsWith("/void", StringComparison.Ordinal))
                live.Remove(path.Split('/')[3]);
            else if (path == "/v2/payments" && live.Add(ReferenceIn(call)))
                opened++;

            live.Count.ShouldBeLessThanOrEqualTo(1, "the provider holds one live payment for an order at a time");
        }

        opened.ShouldBeGreaterThan(0, "no payment was seen being opened, so nothing was asserted");
    }

    private static string ReferenceIn(ILogEntry start)
    {
        string body = start.ResponseMessage!.BodyData!.BodyAsString!;

        return JsonDocument.Parse(body).RootElement.GetProperty("reference").GetString()!;
    }
}
