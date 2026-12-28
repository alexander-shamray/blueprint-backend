using Common.Application;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Provider;
using Payments.Domain.Notifications;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using WireMock.RequestBuilders;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;

// MassTransit declares a Response of its own, so the builder is named rather than imported.
using Response = WireMock.ResponseBuilders.Response;

namespace Payments.Api.Tests;

/// <summary>The end of an order's unpaid attempt, and the next one, over a real broker, engine and the
/// simulator.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class AttemptEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const int Rounds = 20;

    /// <summary>How long a sent message is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_attempt_waiting_on_its_customer_is_voided_and_the_next_is_authorised_at_the_new_amount()
    {
        Guid order = await WaitingAsync();

        await SendAsync(new EndPaymentAttempt(order, 1));

        Keys("/void").ShouldBe([$"void:{order}"]);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);

        await PublishAsync(Repriced(order));
        await SendAsync(new AuthorisePayment(order, 56m, "EUR") { Attempt = 2 });

        (await RowsAsync(order)).ShouldBe(["-1|Authorised|56.0000", "0|Cancelled|45.0000"]);
        Keys("/v2/payments").ShouldBe([$"start:{order}", $"start:{order}-a2"]);
        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(1);
        (await StagedAsync("." + nameof(PaymentDeclined))).ShouldBe(0, "the saga would cancel the order for it");
    }

    [Fact]
    public async Task An_attempt_its_customer_has_paid_is_kept()
    {
        Guid order = await WaitingAsync();
        fixture.Provider
            .Given(Request.Create().WithPath($"/v2/payments/{Reference(order)}").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(200).WithBodyAsJson(new
            {
                reference = Reference(order),
                status = "authorised",
                authorisedMinor = 4500,
                capturedMinor = 0,
                currency = "EUR",
                refunds = Array.Empty<object>()
            }));

        await SendAsync(new EndPaymentAttempt(order, 1));

        (await RowsAsync(order)).ShouldBe(["0|Authorised|45.0000"]);
        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(1);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(0);
        Keys("/void").ShouldBeEmpty();
        (await EndedAttemptAsync(order)).ShouldBeNull();
    }

    [Fact]
    public async Task The_end_of_an_attempt_that_overtakes_its_opening_leaves_nothing_to_open()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order));

        await SendAsync(new EndPaymentAttempt(order, 1));
        await SendAsync(new AuthorisePayment(order, 45m, "EUR"));

        (await RowsAsync(order)).ShouldBe(["0|Cancelled|45.0000"]);
        fixture.Provider.LogEntries.ShouldBeEmpty();
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);
        (await StagedAsync("." + nameof(PaymentDeclined))).ShouldBe(0);
    }

    [Fact]
    [UnrecordedRedelivery(typeof(EndPaymentAttempt))]
    public async Task An_end_redelivered_without_its_inbox_row_is_answered_once()
    {
        Guid order = await WaitingAsync();
        EndPaymentAttempt command = new(order, 1);
        Guid id = Guid.CreateVersion7();
        await SendAsync(command, id);

        // The row a crash after the command's commit would never have written (§9.5).
        await fixture.ForgetInboxAsync(id, MessagingRegistration.CommandsQueue);
        await SendAsync(command, id);

        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);
        Keys("/void").ShouldBe([$"void:{order}"]);
        (await RowsAsync(order)).ShouldBe(["0|Cancelled|45.0000"]);
    }

    [Fact]
    public async Task A_void_whose_commit_fails_is_replayed_under_its_key_and_answered_once()
    {
        Guid order = await WaitingAsync();
        using CommitFault fault = fixture.FailNextCommit();

        await SendAsync(new EndPaymentAttempt(order, 1));

        fault.Fired.ShouldBeTrue("the first unit voided and staged its answer before its commit failed");
        Keys("/void").ShouldBe([$"void:{order}", $"void:{order}"]);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);
        (await RowsAsync(order)).ShouldBe(["0|Cancelled|45.0000"]);
        (await EndedAttemptAsync(order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_void_the_provider_does_not_make_is_retried_by_asking_again()
    {
        Guid order = await WaitingAsync();
        fixture.ProviderGates.FailNextVoid();

        await SendAsync(new EndPaymentAttempt(order, 1));

        fixture.ProviderGates.FaultsFired.ShouldBe(1);
        fixture.Provider.LogEntries
            .Count(e => e.RequestMessage!.Path == $"/v2/payments/{Reference(order)}")
            .ShouldBe(2, "the customer may have paid, which is why the void failed");
        Keys("/void").ShouldBe([$"void:{order}"]);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);
    }

    [Fact]
    public async Task A_payment_and_the_end_of_its_attempt_at_once_come_to_exactly_one_of_the_two()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        int kept = 0;

        for (int round = 0; round < Rounds; round++)
        {
            Guid order = await SeedWaitingAsync();
            string eventId = $"evt_end{round}";

            // The simulator still reads the payment pending, so only the lock and the second read tell the two apart.
            Task notified = NotifyAsync(client, eventId, Reference(order));
            Task ended = EndAsync(order);
            await Task.WhenAll(notified, ended);

            string outcome = await OutcomeAsync(eventId);
            string row = (await RowsAsync(order)).ShouldHaveSingleItem();
            if (row == "0|Authorised|45.0000")
            {
                outcome.ShouldBe(NotificationOutcomes.Applied, $"round {round}");
                (await EndedAttemptAsync(order)).ShouldBeNull($"round {round}");
                kept++;
            }
            else
            {
                // The money came after the end, and the reconciliation loop returns it (ADR-255).
                row.ShouldBe("0|Cancelled|45.0000", $"round {round}");
                outcome.ShouldBe(NotificationOutcomes.Late, $"round {round}");
                (await EndedAttemptAsync(order)).ShouldBe(1, $"round {round}");
            }
        }

        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(kept);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(Rounds - kept);
        Keys("/void").Length.ShouldBe(Rounds - kept, "no payment that was kept is voided");
    }

    [Fact]
    public async Task A_payment_reported_while_its_provider_is_read_is_kept()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        Guid order = await SeedWaitingAsync();
        using ProviderGate gate = fixture.ProviderGates.PauseNextRead();

        Task ended = EndAsync(order);
        await gate.Reached.WaitAsync(DeliveryBudget, Ct);
        await NotifyAsync(client, "evt_held_read", Reference(order));
        gate.Release();
        await ended;

        (await OutcomeAsync("evt_held_read")).ShouldBe(NotificationOutcomes.Applied);
        (await RowsAsync(order)).ShouldBe(["0|Authorised|45.0000"]);
        (await EndedAttemptAsync(order)).ShouldBeNull();
        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(1);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(0);
        Keys("/void").ShouldBeEmpty("the read said pending, and the unit after it read the intent again");
    }

    [Fact]
    public async Task A_payment_reported_while_its_attempt_is_voided_comes_after_the_end()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        Guid order = await SeedWaitingAsync();
        using ProviderGate gate = fixture.ProviderGates.PauseNextVoid();

        Task ended = EndAsync(order);
        await gate.Reached.WaitAsync(DeliveryBudget, Ct);
        Task notified = NotifyAsync(client, "evt_held_void", Reference(order));

        // The unit that voids holds the order's lock, so the report cannot have been applied yet.
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        notified.IsCompleted.ShouldBeFalse();
        gate.Release();
        await Task.WhenAll(ended, notified);

        (await OutcomeAsync("evt_held_void")).ShouldBe(NotificationOutcomes.Late);
        (await RowsAsync(order)).ShouldBe(["0|Cancelled|45.0000"]);
        (await EndedAttemptAsync(order)).ShouldBe(1);
        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(0);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);
        Keys("/void").ShouldBe([$"void:{order}"]);
    }

    [Fact]
    public async Task An_attempt_ended_while_its_provider_starts_it_is_answered_once_the_payment_is_voided()
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order));
        using ProviderGate gate = fixture.PauseNextStart();
        Guid authorise = Guid.CreateVersion7();
        await PostAsync(new AuthorisePayment(order, 45m, "EUR"), authorise);
        await gate.Reached.WaitAsync(DeliveryBudget, Ct);

        await SendAsync(new EndPaymentAttempt(order, 1));

        (await RowsAsync(order)).ShouldBe(["0|Cancelled|45.0000"]);
        (await EndedAttemptAsync(order)).ShouldBe(1);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(0, "the provider holds a payment nobody has undone");
        Keys("/void").ShouldBeEmpty();

        gate.Release();
        await DrainedAsync(authorise);

        Keys("/void").ShouldBe([$"void:{order}"]);
        Keys("/v2/payments").ShouldBe([$"start:{order}"]);
        (await StagedAsync(nameof(PaymentAttemptEnded))).ShouldBe(1);
        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(0);
        (await StagedAsync("." + nameof(PaymentDeclined))).ShouldBe(0);
    }

    private static string Reference(Guid order) => $"psp_03_{order}";

    /// <summary>An order of 45 whose first attempt waits on its customer, as the simulator reads it.</summary>
    private async Task<Guid> WaitingAsync()
    {
        Guid order = Guid.CreateVersion7();
        fixture.Provider
            .Given(Request.Create()
                .WithPath("/v2/payments")
                .UsingPost()
                .WithHeader("Idempotency-Key", $"start:{order}"))
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(201).WithBodyAsJson(new
            {
                status = "action_required",
                reference = Reference(order),
                action = new { kind = "redirect", payload = "https://psp-simulator.invalid/pay" },
                expiresAt = "2100-01-01T00:00:00Z"
            }));

        await PublishAsync(Placed(order));
        await SendAsync(new AuthorisePayment(order, 45m, "EUR"));
        (await RowsAsync(order)).ShouldBe(["0|Pending|45.0000"]);
        return order;
    }

    /// <summary>The same order written straight to the tables, where a round needs no broker.</summary>
    private async Task<Guid> SeedWaitingAsync()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 45, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt, NextCheckAt)
            VALUES
                ({0}, 'Pending', 45, 'EUR', 'default', {2}, 'redirect', N'https://pay.invalid/1',
                 DATEADD(MINUTE, 15, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            Reference(order));
        return order;
    }

    private static async Task NotifyAsync(HttpClient client, string eventId, string reference)
    {
        using HttpRequestMessage request = NotificationSigner.Request(
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret,
            NotificationSigner.Body(eventId, reference, ProviderNotification.Authorised, amountMinor: 4500));
        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The command through the host's own pipeline, and so under a consume's locks.</summary>
    private async Task EndAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Result result = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new EndPaymentAttemptCommand(order, 1), Ct);
        result.IsSuccess.ShouldBeTrue();
    }

    private async Task SendAsync<T>(T message, Guid? messageId = null)
        where T : class
    {
        Guid id = messageId ?? Guid.CreateVersion7();
        await PostAsync(message, id);
        await DrainedAsync(id);
    }

    /// <summary>Sends without waiting, for a consumer the test holds.</summary>
    private async Task PostAsync<T>(T message, Guid id)
        where T : class
    {
        // IBus rather than a resolved ISendEndpointProvider: the registered provider is scoped.
        ISendEndpointProvider sender = fixture.Factory.Services.GetRequiredService<IBus>();
        ISendEndpoint endpoint = await sender.GetSendEndpoint(new Uri($"queue:{MessagingRegistration.CommandsQueue}"));
        await endpoint.Send(message, c => c.MessageId = id, Ct);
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
            Ct);

        await DrainedAsync(message.MessageId);
    }

    /// <summary>Waits for the inbox row, written after the handler's command has committed (§9.5).</summary>
    private async Task DrainedAsync(Guid message)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;

        while ((await fixture.InboxAsync(message)).Count != 1)
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, $"message {message} was not consumed");
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }
    }

    private async Task<string[]> RowsAsync(Guid order)
    {
        string? rows = await fixture.ScalarAsync<string?>(
            """
            SELECT Value = STRING_AGG(CONCAT(Sequence, '|', Status, '|', Amount), ';') WITHIN GROUP (ORDER BY Sequence)
            FROM payments.PaymentIntents
            WHERE OrderId = {0}
            """,
            order);
        return rows?.Split(';') ?? [];
    }

    private Task<int?> EndedAttemptAsync(Guid order) =>
        fixture.ScalarAsync<int?>("SELECT Value = EndedAttempt FROM payments.PaymentOrders WHERE OrderId = {0}", order);

    private Task<string> OutcomeAsync(string eventId) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Outcome FROM payments.PaymentNotifications WHERE EventId = {0}",
            eventId);

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.Contains(type, StringComparison.Ordinal));

    private string[] Keys(string path) =>
    [
        .. fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path!.EndsWith(path, StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].ShouldHaveSingleItem())
    ];

    private static OrderPlaced Placed(Guid order) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        CustomerId = Guid.CreateVersion7(),
        TotalAmount = 45m,
        AuthorisationAmount = 45m,
        Currency = "EUR",
        Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 45m)],
        ErasedUnder = []
    };

    private static OrderRepriced Repriced(Guid order) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        Attempt = 2,
        TotalAmount = 56m,
        AuthorisationAmount = 56m,
        SubtotalAmount = 56m,
        DiscountAmount = 0m,
        ChargesAmount = 0m,
        TaxAmount = 0m,
        Currency = "EUR",
        PriceHeldUntil = DateTimeOffset.UtcNow.AddHours(1),
        Lines = [new RepricedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 56m, 0m, 0m)]
    };
}
