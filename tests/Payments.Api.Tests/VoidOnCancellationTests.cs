using System.Text.Json;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Infrastructure.Outbox;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Payments.TestSupport;
using Shouldly;
using WireMock.RequestBuilders;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;

// MassTransit declares a Response of its own, so the builder is named rather
// than imported: one `using` would make every Response in this file ambiguous.
using Response = WireMock.ResponseBuilders.Response;

namespace Payments.Api.Tests;

/// <summary><c>OrderCancelled</c> over a real broker and engine, since the order's lock is SQL Server's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class VoidOnCancellationTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long a sent message is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_cancellation_after_an_authorisation_voids_it_once_and_publishes_PaymentRefunded()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        await PublishAsync(Cancelled(order));

        (await RefundCount(order)).ShouldBe(1);
        VoidCalls().ShouldBe(1);
        (await StagedAsync("PaymentRefunded")).ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_states_its_amount_at_the_currencys_exponent_not_the_columns_scale()
    {
        // ADR-067: Notifications renders the wire's decimal at its own scale, so this producer owns the exponent. The
        // authorisation is read back from decimal(19,4), which is where a four-place scale would come from.
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        await PublishAsync(Cancelled(order));

        OutboxMessage refunded = (await fixture.OutboxAsync())
            .Single(r => r.MessageType.Contains(nameof(PaymentRefunded), StringComparison.Ordinal));

        using JsonDocument payload = JsonDocument.Parse(refunded.Payload);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.Amount)).GetRawText().ShouldBe(
            "42.10",
            "euros have two places; the column's four are not the refund's");
    }

    [Fact]
    public async Task A_second_cancellation_under_a_fresh_id_refunds_nothing_more()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));
        await PublishAsync(Cancelled(order));

        await PublishAsync(Cancelled(order));

        (await RefundCount(order)).ShouldBe(1);
        VoidCalls().ShouldBe(1);
        (await StagedAsync("PaymentRefunded")).ShouldBe(1, "the refund was published; a repeat is not a second refund");
    }

    [Fact]
    public async Task A_cancellation_of_a_declined_payment_publishes_nothing()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 10.01m));
        await SendAsync(new AuthorisePayment(order, 10.01m, "EUR"));

        await PublishAsync(Cancelled(order));

        (await RefundCount(order)).ShouldBe(0);
        VoidCalls().ShouldBe(0);
        (await StagedAsync("PaymentRefunded")).ShouldBe(0, "ADR-047: PaymentRefunded means money moved back");
    }

    [Fact]
    public async Task A_cancellation_arriving_mid_start_does_not_wait_and_the_answer_is_voided()
    {
        // ADR-235: no lock is held while the provider is asked, so the cancellation is consumed at once and the
        // answer that follows finds the intent cancelled.
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        Guid command = Guid.CreateVersion7();
        using ProviderGate gate = fixture.PauseNextStart();

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"), drain: false, messageId: command);
        await gate.Reached.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken);
        (await StatusAsync(order)).ShouldBe("Pending", "the first unit committed before the provider was asked");

        await PublishAsync(Cancelled(order));

        (await StatusAsync(order)).ShouldBe("Cancelled", "the cancellation did not wait for the provider's answer");
        (await StagedAsync("PaymentDeclined")).ShouldBe(1, "the verdict the saga's compensation waits on");
        VoidCalls().ShouldBe(0, "there was no reference to cancel yet");

        gate.Release();
        await Eventually(
            async () => (await fixture.InboxAsync(command)).Count,
            expected: 1,
            because: "the authorisation is consumed once its answer has been undone");

        (await StatusAsync(order)).ShouldBe("Cancelled");
        (await ReferenceAsync(order)).ShouldNotBeNull("so a redelivery finds the payment already undone");
        VoidCalls().ShouldBe(1, "the authorisation the provider gave was released");
        AuthoriseCalls().ShouldBe(1);
        (await StagedAsync("PaymentAuthorised")).ShouldBe(0, "a cancelled order is never reported authorised");
        (await StagedAsync("PaymentDeclined")).ShouldBe(1);
        (await RefundCount(order)).ShouldBe(0, "nothing was held when the cancellation was recorded");
    }

    [Fact]
    public async Task A_void_after_a_cancellation_that_fails_is_retried_under_the_same_start_key()
    {
        // The retry finds a cancelled intent with no reference and asks what the provider holds under the start
        // key (ADR-253). The simulator keeps no state and holds a payment for a key ending so; the retry then
        // starts again under that key and undoes the answer. The fault is short of the wire, so the hop's
        // breaker, which the collection's host shares, counts nothing.
        Guid order = Guid.Parse($"{Guid.CreateVersion7().ToString()[..^4]}0a17");
        await PublishAsync(Placed(order, 42.10m));
        Guid command = Guid.CreateVersion7();
        using ProviderGate gate = fixture.PauseNextStart();

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"), drain: false, messageId: command);
        await gate.Reached.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken);
        await PublishAsync(Cancelled(order));
        fixture.ProviderGates.FailNextVoid();

        gate.Release();
        await Eventually(
            async () => (await fixture.InboxAsync(command)).Count,
            expected: 1,
            because: "the retry starts again, voids, and is consumed");

        fixture.ProviderGates.FaultsFired.ShouldBe(1, "the first void failed and its unit rolled back");
        (await ReferenceAsync(order)).ShouldNotBeNull();
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path == "/v2/payments")
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .ShouldBe([$"start:{order}", $"start:{order}"], "the retry asks again under the same key");
        fixture.Provider.LogEntries
            .Count(e => e.RequestMessage!.Path == $"/v2/starts/start:{order}")
            .ShouldBe(1, "the retry asked before it started again");
        VoidCalls().ShouldBe(1, "the one void that reached the provider");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(0);
        (await StagedAsync("PaymentDeclined")).ShouldBe(1);
    }

    [Fact]
    public async Task A_cancellation_of_a_payment_awaiting_its_customer_voids_it_and_declines()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.03m));
        await SendAsync(new AuthorisePayment(order, 42.03m, "EUR"));
        (await StatusAsync(order)).ShouldBe("Pending");

        await PublishAsync(Cancelled(order));

        (await StatusAsync(order)).ShouldBe("Cancelled");
        VoidCalls().ShouldBe(1, "the payment the customer could still complete is cancelled at the provider");
        (await StagedAsync("PaymentDeclined")).ShouldBe(1);
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM payments.PaymentIntents
            WHERE OrderId = {0} AND ActionValue IS NULL AND DeclineReason = 'order_cancelled'
            """,
            order))
            .ShouldBe(1, "the action goes with the status that could use it");
        (await RefundCount(order)).ShouldBe(0, "ADR-047: PaymentRefunded means money moved back, and none was held");
    }

    [Fact]
    public async Task A_void_whose_commit_fails_is_replayed_under_the_same_key_and_refunds_once()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));
        using CommitFault fault = fixture.FailNextCommit();

        await PublishAsync(Cancelled(order));

        fault.Fired.ShouldBeTrue("the first unit voided and staged the refund before its commit failed");
        (await RefundCount(order)).ShouldBe(1);
        (await StagedAsync("PaymentRefunded")).ShouldBe(1, "the rolled-back unit's refund event went with it");
        VoidCalls().ShouldBe(2, "the retry replayed the void rather than skipping it");
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path.EndsWith("/void", StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .Distinct()
            .ShouldHaveSingleItem()
            .ShouldBe($"void:{order}");
    }

    [Fact]
    public async Task A_void_the_provider_refuses_as_a_mismatch_is_not_retried()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/*/void").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(409));

        // The error queue outlives the fixture's reset, so another test's fault may already be in it.
        string errors = $"{MessagingRegistration.EventsQueue}_error";
        int before = await fixture.QueueDepthAsync(errors);

        await PublishAsync(Cancelled(order), drain: false);

        await Eventually(
            () => fixture.QueueDepthAsync(errors),
            expected: before + 1,
            because: "a 409 on the void key is excluded from retry and faults straight to the error queue");
        VoidCalls().ShouldBe(1, "one consumer attempt, and the provider was asked once");
        (await RefundCount(order)).ShouldBe(0);
    }

    [Fact]
    public async Task A_cancellation_on_a_channel_the_host_does_not_configure_is_not_retried()
    {
        // ADR-234: no retry restores a channel the configuration no longer names, so the endpoint faults at once.
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET Channel = 'retired' WHERE OrderId = {0}",
            order);

        // The error queue outlives the fixture's reset, so another test's fault may already be in it.
        string errors = $"{MessagingRegistration.EventsQueue}_error";
        int before = await fixture.QueueDepthAsync(errors);

        await PublishAsync(Cancelled(order), drain: false);

        await Eventually(
            () => fixture.QueueDepthAsync(errors),
            expected: before + 1,
            because: "an unknown channel is excluded from retry and faults straight to the error queue");
        fixture.ProviderGates.UnknownChannels.ShouldBe(1, "one consumer attempt looked the channel up");
        VoidCalls().ShouldBe(0, "no configured provider was asked to void another channel's payment");
        (await RefundCount(order)).ShouldBe(0);
    }

    /// <summary>Sends and, when draining, waits for the inbox row under the transport id (§9.5).</summary>
    private async Task SendAsync(AuthorisePayment message, bool drain = true, Guid? messageId = null)
    {
        Guid id = messageId ?? Guid.CreateVersion7();

        // IBus rather than a resolved ISendEndpointProvider: the bus is one,
        // and the registered provider is scoped, which the root refuses.
        ISendEndpointProvider sender = fixture.Factory.Services.GetRequiredService<IBus>();
        ISendEndpoint endpoint = await sender.GetSendEndpoint(new Uri($"queue:{MessagingRegistration.CommandsQueue}"));

        await endpoint.Send(message, c => c.MessageId = id, TestContext.Current.CancellationToken);

        if (drain)
        {
            await Eventually(
                async () => (await fixture.InboxAsync(id)).Count,
                expected: 1,
                because: "the inbox row is written after the command has committed (§9.5)");
        }
    }

    private async Task PublishAsync<T>(T message, bool drain = true)
        where T : class, IIntegrationEvent
    {
        await fixture.Factory.Services.GetRequiredService<IBus>().Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            TestContext.Current.CancellationToken);

        if (drain)
        {
            await Eventually(
                async () => (await fixture.InboxAsync(message.MessageId)).Count,
                expected: 1,
                because: "the inbox row is written after the handler's command has committed (§9.5)");
        }
    }

    private static OrderPlaced Placed(Guid order, decimal total = 42.10m) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        CustomerId = Guid.CreateVersion7(),
        TotalAmount = total,
        AuthorisationAmount = total,
        Currency = "EUR",
        Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, total)],
        ErasedUnder = []
    };

    private static OrderCancelled Cancelled(Guid order) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        CustomerId = Guid.CreateVersion7(),
        Reason = CancelReasons.CustomerRequest
    };

    // A subquery, so an order with no intent reads as one null row rather
    // than as no rows, which ScalarAsync's SingleAsync refuses.
    private Task<string?> StatusAsync(Guid order) =>
        fixture.ScalarAsync<string?>(
            "SELECT Value = (SELECT Status FROM payments.PaymentIntents WHERE OrderId = {0})",
            order);

    private Task<string?> ReferenceAsync(Guid order) =>
        fixture.ScalarAsync<string?>(
            "SELECT Value = (SELECT Reference FROM payments.PaymentIntents WHERE OrderId = {0})",
            order);

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.Contains(type, StringComparison.Ordinal));

    private Task<int> RefundCount(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    private int VoidCalls() =>
        fixture.Provider.LogEntries.Count(e =>
            e.RequestMessage!.Path.EndsWith("/void", StringComparison.Ordinal));

    private int AuthoriseCalls() =>
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Path == "/v2/payments");

    /// <summary>Polls rather than sleeps, over a budget a redelivery on the ladder's clock can widen.</summary>
    private static async Task Eventually(Func<Task<int>> read, int expected, string because, TimeSpan? budget = null)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + (budget ?? DeliveryBudget);
        int actual = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            actual = await read();

            if (actual == expected)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        actual.ShouldBe(expected, because);
    }
}
