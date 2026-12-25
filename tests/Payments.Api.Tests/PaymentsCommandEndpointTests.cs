using System.Diagnostics;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Payments.Infrastructure.Messaging;
using Payments.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>§3.2's Accepts column for Payments over a real broker, whose delayed redelivery is ADR-021's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PaymentsCommandEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long a sent message is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_placed_order_is_authorised_and_PaymentAuthorised_is_staged()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        (await StatusAsync(order)).ShouldBe("Authorised");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);
        ProviderCalls().ShouldBe(1);
    }

    [Fact]
    public async Task A_scripted_decline_stages_PaymentDeclined()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 10.01m));

        await SendAsync(new AuthorisePayment(order, 10.01m, "EUR"));

        (await StatusAsync(order)).ShouldBe("Declined");
        (await StagedAsync("PaymentDeclined")).ShouldBe(1);
    }

    [Fact]
    public async Task A_payment_taken_in_one_step_lets_the_order_proceed_and_its_cancellation_refunds_it()
    {
        // ADR-387: the simulator takes an amount ending 06 in one step.
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.06m));

        await SendAsync(new AuthorisePayment(order, 42.06m, "EUR"));

        (await StatusAsync(order)).ShouldBe("Captured");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await StagedAsync("PaymentDeclined")).ShouldBe(0);

        await PublishAsync(Cancelled(order));

        (await StatusAsync(order)).ShouldBe("Captured");
        (await StagedAsync("PaymentRefunded")).ShouldBe(1);
        (await StagedAsync("PaymentDeclined")).ShouldBe(0);
    }

    [Fact]
    public async Task An_authorisation_before_its_order_waits_and_succeeds_when_the_order_lands()
    {
        Guid order = Guid.CreateVersion7();
        Guid command = Guid.CreateVersion7();

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"), drain: false, messageId: command);
        await fixture.Orders.Locked(order).WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken);
        (await StatusAsync(order)).ShouldBeNull("§3.2: a missing record is a wait, not a decline");
        (await StagedAsync("PaymentDeclined")).ShouldBe(0);

        await PublishAsync(Placed(order, 42.10m));

        await Eventually(
            async () => await StatusAsync(order) == "Authorised" ? 1 : 0,
            expected: 1,
            because: "the first redelivery, RedeliveryLadder.Intervals[0] later, finds the record",
            budget: RedeliveryLadder.Intervals[0] + TimeSpan.FromSeconds(30));

        // The intent commits before the inbox row does (§9.5), so the test
        // ends on the settled state rather than racing the next reset.
        await Eventually(
            async () => (await fixture.InboxAsync(command)).Count,
            expected: 1,
            because: "the redelivered command is consumed once its unit has committed");

        // The delayed exchange's wait, not an immediate retry's: a retry
        // would find the record within seconds and pass everything above.
        IReadOnlyList<long> locks = fixture.Orders.LockedAt(order);
        Stopwatch.GetElapsedTime(locks[0], locks[^1]).ShouldBeGreaterThanOrEqualTo(
            RedeliveryLadder.Intervals[0],
            "the attempt that found the record is the redelivery's (§3.2)");
    }

    [Fact]
    public async Task A_cancellation_before_the_authorisation_answers_order_cancelled_and_calls_nobody()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await PublishAsync(Cancelled(order));

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        (await StatusAsync(order)).ShouldBe("Declined");
        (await fixture.ScalarAsync<string>(
            "SELECT Value = DeclineReason FROM payments.PaymentIntents WHERE OrderId = {0}",
            order))
            .ShouldBe("order_cancelled");
        ProviderCalls().ShouldBe(0, "ADR-049");
    }

    [Fact]
    public async Task A_mismatch_charges_nothing_and_is_not_retried()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));

        // The error queue outlives the fixture's reset, so another test's fault may already be in it.
        string errors = $"{MessagingRegistration.CommandsQueue}_error";
        int before = await fixture.QueueDepthAsync(errors);

        await SendAsync(new AuthorisePayment(order, 99.99m, "EUR"), drain: false);

        await Eventually(
            () => fixture.QueueDepthAsync(errors),
            expected: before + 1,
            because: "a mismatch is excluded from retry and faults straight to the error queue §13.6 pages on");
        (await StatusAsync(order)).ShouldBeNull();
        ProviderCalls().ShouldBe(0);
        (await fixture.InboxAsync()).ShouldNotContain(
            m => m.Endpoint == MessagingRegistration.CommandsQueue,
            "a fault is not consumed, so no inbox row is written");
    }

    [Fact]
    public async Task A_resend_under_a_fresh_id_is_acknowledged_without_a_second_charge_or_verdict()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        (await StagedAsync("PaymentAuthorised")).ShouldBe(1, "the first verdict is the only one");
        ProviderCalls().ShouldBe(1, "one charge");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(AuthorisePayment))]
    public async Task A_command_redelivered_without_its_inbox_row_is_acknowledged_without_a_second_charge()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        AuthorisePayment authorise = new(order, 42.10m, "EUR");
        Guid command = Guid.CreateVersion7();
        await SendAsync(authorise, messageId: command);

        // The row a crash after the command's commit would never have written (§9.5).
        await fixture.ForgetInboxAsync(command, MessagingRegistration.CommandsQueue);
        await SendAsync(authorise, messageId: command);

        (await StatusAsync(order)).ShouldBe("Authorised");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1, "the existing intent is the answer");
        ProviderCalls().ShouldBe(1, "one charge");
    }

    [Fact]
    public async Task A_commit_that_fails_after_the_verdict_is_staged_is_retried_without_a_second_charge()
    {
        // ADR-235: the provider is asked between the two units, so the retry of the second is not a second call.
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        using CommitFault fault = fixture.FailNextCommit();

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        fault.Fired.ShouldBeTrue("the second unit reached its commit with the verdict's outbox row staged");
        (await StatusAsync(order)).ShouldBe("Authorised");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1, "the rolled-back unit's outbox row went with it");
        ProviderCalls().ShouldBe(1, "the answer was in hand, and only the unit that records it ran again");
    }

    [Theory]
    [InlineData(42.03, "redirect", "https://psp-simulator.invalid/pay/")]
    [InlineData(42.04, "display", "SIMULATED-CODE-")]
    public async Task An_amount_that_needs_the_customer_leaves_a_pending_intent_and_publishes_no_verdict(
        decimal amount,
        string kind,
        string valuePrefix)
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, amount));

        await SendAsync(new AuthorisePayment(order, amount, "EUR"));

        (await StatusAsync(order)).ShouldBe("Pending");
        (await ColumnAsync(order, "ActionKind")).ShouldBe(kind);
        (await ColumnAsync(order, "ActionValue")).ShouldStartWith(valuePrefix, Case.Sensitive);
        (await ColumnAsync(order, "Reference")).ShouldNotBeNull();
        (await StagedAsync("PaymentAuthorised")).ShouldBe(0);
        (await StagedAsync("PaymentDeclined")).ShouldBe(0, "the saga waits on a verdict, and this is not one");
        fixture.Provider.LogEntries
            .Count(e => e.RequestMessage!.Path.EndsWith("/void", StringComparison.Ordinal))
            .ShouldBe(0, "ADR-235: a payment that waits on its customer is no longer cancelled");
    }

    [Fact]
    public async Task A_start_that_fails_is_retried_and_finishes_the_pending_intent()
    {
        // Short of the wire, so the hop's breaker, which the collection's host shares, counts nothing.
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, 42.10m));
        fixture.ProviderGates.FailNextStart();

        await SendAsync(new AuthorisePayment(order, 42.10m, "EUR"));

        fixture.ProviderGates.FaultsFired.ShouldBe(1, "the first attempt committed the intent and then failed");
        (await StatusAsync(order)).ShouldBe("Authorised", "the retry found the pending intent and asked again");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path == "/v2/payments")
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .ShouldHaveSingleItem()
            .ShouldBe($"start:{order}");
    }

    [Fact]
    public async Task No_log_line_holds_the_action()
    {
        // ADR-235: the value is a bearer's. The reference is searched for first, so an empty capture cannot pass.
        Guid redirect = Guid.CreateVersion7();
        Guid display = Guid.CreateVersion7();
        await PublishAsync(Placed(redirect, 42.03m));
        await PublishAsync(Placed(display, 42.04m));

        await SendAsync(new AuthorisePayment(redirect, 42.03m, "EUR"));
        await SendAsync(new AuthorisePayment(display, 42.04m, "EUR"));

        IReadOnlyCollection<string> lines = fixture.CapturedLogs.Everything;
        string reference = (await ColumnAsync(redirect, "Reference"))!;
        lines.ShouldContain(l => l.Contains(reference, StringComparison.Ordinal), "the capture sees this consume");

        string url = (await ColumnAsync(redirect, "ActionValue"))!;
        string code = (await ColumnAsync(display, "ActionValue"))!;
        lines.ShouldNotContain(l => l.Contains(url, StringComparison.Ordinal));
        lines.ShouldNotContain(l => l.Contains(code, StringComparison.Ordinal));
        lines.ShouldNotContain(l => l.Contains("psp-simulator.invalid/pay", StringComparison.Ordinal));
        lines.ShouldNotContain(l => l.Contains("SIMULATED-CODE", StringComparison.Ordinal));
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

    // The column is the test's own literal, never a caller's text.
    private Task<string?> ColumnAsync(Guid order, string column) =>
        fixture.ScalarAsync<string?>(
            $"SELECT Value = (SELECT {column} FROM payments.PaymentIntents WHERE OrderId = {{0}})",
            order);

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.Contains(type, StringComparison.Ordinal));

    private int ProviderCalls() =>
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
