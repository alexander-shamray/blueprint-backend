using System.Diagnostics.Metrics;
using System.Text.Json;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Intents.TakeCapture;
using Payments.TestSupport;
using Shouldly;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;
using Response = WireMock.ResponseBuilders.Response;

namespace Payments.Api.Tests;

/// <summary>ADR-257's capture over a real broker, engine and the simulator: both triggers and what follows.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class CaptureEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long a sent message is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_dispatch_captures_the_orders_total_and_stages_PaymentCaptured()
    {
        Guid order = await AuthorisedAsync(42.10m);

        await PublishAsync(Dispatched(order));

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await ColumnAsync(order, "CONVERT(varchar(30), CapturedAmount)")).ShouldBe("42.1000");
        (await ColumnAsync(order, "CONVERT(varchar(40), CapturedAt)")).ShouldNotBeNull();
        CaptureCalls().ShouldBe(1);
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(0);
    }

    [Fact]
    public async Task A_capture_states_its_amount_at_the_currencys_exponent_and_goes_under_the_orders_key()
    {
        Guid order = await AuthorisedAsync(42.10m);

        await PublishAsync(Dispatched(order));

        OutboxMessage captured = (await fixture.OutboxAsync())
            .Single(r => r.MessageType.Contains(nameof(PaymentCaptured), StringComparison.Ordinal));

        using JsonDocument payload = JsonDocument.Parse(captured.Payload);
        payload.RootElement.GetProperty(nameof(PaymentCaptured.Amount)).GetRawText().ShouldBe("42.10");
        payload.RootElement.GetProperty(nameof(PaymentCaptured.Channel)).GetString().ShouldBe("default");

        fixture.Provider.LogEntries
            .Single(e => e.RequestMessage!.Path!.EndsWith("/capture", StringComparison.Ordinal))
            .RequestMessage!.Headers!["Idempotency-Key"]
            .ShouldHaveSingleItem()
            .ShouldBe($"capture:{order}");
    }

    [Fact]
    public async Task The_same_dispatch_under_a_fresh_id_captures_nothing_more()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await PublishAsync(Dispatched(order));

        await PublishAsync(Dispatched(order));

        CaptureCalls().ShouldBe(1, "the second finds the intent captured and asks nobody");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
    }

    [Fact]
    public async Task A_capture_the_provider_declines_stages_PaymentCaptureFailed_once_and_stays_authorised()
    {
        // The simulator declines the capture of a payment whose amount ended 07.
        Guid order = await AuthorisedAsync(10.07m);

        await PublishAsync(Dispatched(order));

        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");
        (await ColumnAsync(order, "CaptureFailureReason")).ShouldBe("capture_expired");
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(1);
        (await StagedAsync("PaymentCaptured")).ShouldBe(0);

        // A later trigger asks nobody again and reports nothing twice.
        await SendAsync(new CapturePayment(order, 10.07m, "EUR"));

        CaptureCalls().ShouldBe(1);
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(1);
    }

    [Fact]
    public async Task CapturePayment_for_a_lower_amount_captures_it_and_the_dispatch_after_it_changes_nothing()
    {
        Guid order = await AuthorisedAsync(42.10m);

        await SendAsync(new CapturePayment(order, 40.00m, "EUR"));

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await ColumnAsync(order, "CONVERT(varchar(30), CapturedAmount)")).ShouldBe("40.0000");

        await PublishAsync(Dispatched(order));

        CaptureCalls().ShouldBe(1);
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await ColumnAsync(order, "CONVERT(varchar(30), CapturedAmount)")).ShouldBe("40.0000");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(CapturePayment))]
    public async Task A_command_redelivered_without_its_inbox_row_is_acknowledged_without_a_second_capture()
    {
        Guid order = await AuthorisedAsync(42.10m);
        CapturePayment capture = new(order, 42.10m, "EUR");
        Guid command = Guid.CreateVersion7();
        await SendAsync(capture, command);

        // The row a crash after the command's commit would never have written (§9.5).
        await fixture.ForgetInboxAsync(command, MessagingRegistration.CommandsQueue);
        await SendAsync(capture, command);

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1, "the captured intent is the answer");
        CaptureCalls().ShouldBe(1, "one capture");
    }

    [Fact]
    public async Task A_commit_that_fails_after_the_capture_is_retried_under_the_same_key()
    {
        // ADR-257: the provider is asked inside the unit, so its retry asks again and the key makes that a replay.
        Guid order = await AuthorisedAsync(42.10m);
        using CommitFault fault = fixture.FailNextCommit();

        await PublishAsync(Dispatched(order));

        fault.Fired.ShouldBeTrue("the unit reached its commit with the capture's outbox row staged");
        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1, "the rolled-back unit's outbox row went with it");
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path!.EndsWith("/capture", StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .ShouldBe([$"capture:{order}", $"capture:{order}"]);
    }

    [Fact]
    public async Task The_capture_key_under_other_figures_faults_unretried_and_the_dispatch_still_completes()
    {
        // ADR-257: what a dispatch's capture whose commit failed leaves, the key spent at the provider on the total.
        Guid order = await AuthorisedAsync(42.10m);
        fixture.Provider
            .Given(Request.Create()
                .WithPath("/v2/payments/*/capture")
                .UsingPost()
                .WithBody(new JsonPartialMatcher("{\"amountMinor\":4000}")))
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(409));

        // The error queue outlives the fixture's reset, so another test's fault may already be in it.
        string errors = $"{MessagingRegistration.CommandsQueue}_error";
        int before = await fixture.QueueDepthAsync(errors);

        await SendAsync(new CapturePayment(order, 40.00m, "EUR"), drain: false);

        await Eventually(
            () => fixture.QueueDepthAsync(errors),
            expected: before + 1,
            because: "a 409 on the capture key is excluded from retry and faults straight to the error queue");
        CaptureCalls().ShouldBe(1, "one consumer attempt, and the provider was asked once");
        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");
        (await ColumnAsync(order, "CaptureFailureReason")).ShouldBeNull("a mismatch is no decline");
        (await StagedAsync("PaymentCaptured")).ShouldBe(0);
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(0);

        await PublishAsync(Dispatched(order));

        (await ColumnAsync(order, "CONVERT(varchar(30), CapturedAmount)")).ShouldBe("42.1000");
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path!.EndsWith("/capture", StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .ShouldBe([$"capture:{order}", $"capture:{order}"]);
    }

    [Fact]
    public async Task A_capture_is_counted_once_its_unit_commits_by_channel_and_outcome()
    {
        Guid taken = await AuthorisedAsync(42.10m);
        Guid refused = await AuthorisedAsync(10.07m);
        Guid released = await AuthorisedAsync(42.10m);
        await PublishAsync(Cancelled(released));

        List<string> counted = [];
        using MeterListener listener = Captures(counted);

        // §13.3: the first unit captures at the provider and rolls back, so it is no capture yet.
        using (CommitFault fault = fixture.FailNextCommit())
        {
            await PublishAsync(Dispatched(taken));
            fault.Fired.ShouldBeTrue();
        }

        await PublishAsync(Dispatched(refused));
        await PublishAsync(Dispatched(released));

        // A second trigger of each, which changes nothing.
        await SendAsync(new CapturePayment(taken, 42.10m, "EUR"));
        await SendAsync(new CapturePayment(refused, 10.07m, "EUR"));
        await SendAsync(new CapturePayment(released, 42.10m, "EUR"));

        counted.ShouldBe(
            [
                $"default:{CaptureOutcome.Captured}",
                $"default:{CaptureOutcome.Declined}",
                $"default:{CaptureOutcome.Voided}"
            ]);
    }

    [Fact]
    public async Task CapturePayment_for_more_than_was_authorised_is_acknowledged_and_calls_nobody()
    {
        Guid order = await AuthorisedAsync(42.10m);

        await SendAsync(new CapturePayment(order, 42.11m, "EUR"));

        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");
        CaptureCalls().ShouldBe(0);
        (await fixture.OutboxAsync())
            .ShouldNotContain(r => r.MessageType.Contains("PaymentCapture", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancellation_after_a_capture_refunds_what_was_taken_and_publishes_PaymentRefunded()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SendAsync(new CapturePayment(order, 40.00m, "EUR"));

        await PublishAsync(Cancelled(order));

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        RefundCalls().ShouldBe(1);
        VoidCalls().ShouldBe(0, "a void does not return money that was taken");
        (await RefundedAmountAsync(order)).ShouldBe("40.0000");

        OutboxMessage refunded = (await fixture.OutboxAsync())
            .Single(r => r.MessageType.Contains(nameof(PaymentRefunded), StringComparison.Ordinal));

        using JsonDocument payload = JsonDocument.Parse(refunded.Payload);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.Amount)).GetRawText().ShouldBe("40.00");

        // A second cancellation under a fresh id refunds nothing more.
        await PublishAsync(Cancelled(order));

        RefundCalls().ShouldBe(1);
        (await StagedAsync("PaymentRefunded")).ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_the_provider_only_accepts_is_a_row_that_waits_and_publishes_nothing_yet()
    {
        // The simulator only accepts a refund of a payment whose amount ended 08.
        Guid order = await AuthorisedAsync(10.08m);
        await PublishAsync(Dispatched(order));
        (await ColumnAsync(order, "Status")).ShouldBe("Captured");

        await PublishAsync(Cancelled(order));

        RefundCalls().ShouldBe(1);
        (await RefundedAmountAsync(order)).ShouldBe("10.0800");
        (await fixture.ScalarAsync<string>(
            "SELECT Value = (SELECT Status FROM payments.Refunds WHERE OrderId = {0})",
            order))
            .ShouldBe("Accepted", "ADR-258: the row says the money is on its way, not that it is back");
        (await StagedAsync("PaymentRefunded")).ShouldBe(0);
        (await ColumnAsync(order, "CONVERT(varchar(40), NextCheckAt)"))
            .ShouldNotBeNull("the loop settles it where no notification does");
    }

    /// <summary>Collects this host's capture counter, never one matched by name: a listener is process-wide.</summary>
    private MeterListener Captures(List<string> counted)
    {
        Meter mine = fixture.Factory.Services.GetRequiredService<IMeterFactory>().Create(CaptureMetrics.MeterName);
        MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter, mine) && instrument.Name == "payments.captures")
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            Dictionary<string, object?> read = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            lock (counted)
                counted.Add($"{read["channel"]}:{read["outcome"]}");
        });
        listener.Start();

        return listener;
    }

    /// <summary>An order placed and authorised over the broker, as the saga leaves it before despatch.</summary>
    private async Task<Guid> AuthorisedAsync(decimal total)
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, total));
        await SendAsync(new AuthorisePayment(order, total, "EUR"));
        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");

        return order;
    }

    /// <summary>Sends and waits for the inbox row under the transport id (§9.5).</summary>
    private async Task SendAsync<T>(T message, Guid? messageId = null, bool drain = true)
        where T : class
    {
        Guid id = messageId ?? Guid.CreateVersion7();

        // IBus rather than a resolved ISendEndpointProvider: the registered provider is scoped.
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

    private async Task PublishAsync<T>(T message)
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

        await Eventually(
            async () => (await fixture.InboxAsync(message.MessageId)).Count,
            expected: 1,
            because: "the inbox row is written after the handler's command has committed (§9.5)");
    }

    private static OrderPlaced Placed(Guid order, decimal total) => new()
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

    private static ShipmentDispatched Dispatched(Guid order) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        TrackingNumber = "TRK-1"
    };

    // The column is the test's own literal, never a caller's text.
    private Task<string?> ColumnAsync(Guid order, string column) =>
        fixture.ScalarAsync<string?>(
            $"SELECT Value = (SELECT {column} FROM payments.PaymentIntents WHERE OrderId = {{0}})",
            order);

    private Task<string?> RefundedAmountAsync(Guid order) =>
        fixture.ScalarAsync<string?>(
            "SELECT Value = (SELECT CONVERT(varchar(30), Amount) FROM payments.Refunds WHERE OrderId = {0})",
            order);

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.EndsWith(type, StringComparison.Ordinal));

    private int CaptureCalls() => Calls("/capture");

    private int RefundCalls() => Calls("/refunds");

    private int VoidCalls() => Calls("/void");

    private int Calls(string suffix) =>
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Path!.EndsWith(suffix, StringComparison.Ordinal));

    /// <summary>Polls rather than sleeps, over a budget generous for a loaded runner.</summary>
    private static async Task Eventually(Func<Task<int>> read, int expected, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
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
