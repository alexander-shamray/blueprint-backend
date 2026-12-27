using System.Net;
using System.Net.Http.Json;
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
using Payments.Application.Admin.GetPayment;
using Payments.Application.Intents.GetPaymentAction;
using Payments.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>ADR-372's second payment of an order over a real broker, engine and the simulator.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SupplementEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long a sent message is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_supplement_is_authorised_beside_the_first_payment_and_answered_by_a_verdict_of_its_own()
    {
        Guid order = await AuthorisedAsync(42.10m);

        await SupplementAsync(order, 5.20m);

        (await RowsAsync(order)).ShouldBe(["0|Authorised|42.1000", "1|Authorised|5.2000"]);
        StartKeys().ShouldBe([$"start:{order}", $"start:{order}-1"]);
        (await StagedAsync("." + nameof(PaymentAuthorised))).ShouldBe(1, "the saga hears of the first payment alone");

        using JsonDocument verdict = JsonDocument.Parse(
            (await fixture.OutboxAsync())
                .Single(r => r.MessageType.Contains(nameof(SupplementaryPaymentAuthorised), StringComparison.Ordinal))
                .Payload);
        verdict.RootElement.GetProperty(nameof(SupplementaryPaymentAuthorised.OrderId)).GetGuid().ShouldBe(order);
        verdict.RootElement.GetProperty(nameof(SupplementaryPaymentAuthorised.Sequence)).GetInt32().ShouldBe(1);
        verdict.RootElement.GetProperty(nameof(SupplementaryPaymentAuthorised.Amount)).GetRawText().ShouldBe("5.20");
    }

    [Fact]
    public async Task A_supplement_the_provider_declines_says_so_and_leaves_the_first_payment_held()
    {
        Guid order = await AuthorisedAsync(42.10m);

        // The simulator declines a start whose amount ends 01.
        await SupplementAsync(order, 5.01m);

        (await RowsAsync(order)).ShouldBe(["0|Authorised|42.1000", "1|Declined|5.0100"]);
        (await StagedAsync(nameof(SupplementaryPaymentDeclined))).ShouldBe(1);
        (await StagedAsync("." + nameof(PaymentDeclined))).ShouldBe(0, "the saga would cancel the order for it");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(AuthoriseSupplementaryPayment))]
    public async Task A_supplement_redelivered_without_its_inbox_row_is_acknowledged_without_a_second_start()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await PublishAsync(Accepted(order, 5.20m));
        AuthoriseSupplementaryPayment command = new(order, 1, 5.20m, "EUR");
        Guid id = Guid.CreateVersion7();
        await SendAsync(command, id);

        // The row a crash after the command's commit would never have written (§9.5).
        await fixture.ForgetInboxAsync(id, MessagingRegistration.CommandsQueue);
        await SendAsync(command, id);

        StartKeys().Count(k => k == $"start:{order}-1").ShouldBe(1);
        (await StagedAsync(nameof(SupplementaryPaymentAuthorised))).ShouldBe(1);
    }

    [Fact]
    public async Task A_proposal_that_closes_releases_its_supplement_and_nothing_else()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SupplementAsync(order, 5.20m);

        await PublishAsync(Closed(order));

        Keys("/void").ShouldBe([$"void:{order}-1"]);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0} AND Sequence = 1 AND Kind = 'Void'",
            order)).ShouldBe(1);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}",
            order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_despatch_takes_the_amended_total_from_both_payments()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SupplementAsync(order, 5.20m);
        await PublishAsync(Amended(order, 47.30m));

        await PublishAsync(Dispatched(order));

        (await RowsAsync(order)).ShouldBe(["0|Captured|42.1000", "1|Captured|5.2000"]);
        Keys("/capture").ShouldBe([$"capture:{order}", $"capture:{order}-1"], ignoreOrder: true);
        (await StagedAsync(nameof(PaymentCaptured))).ShouldBe(2);
    }

    [Fact]
    public async Task A_despatch_before_the_supplement_is_applied_takes_what_was_ordered_from_the_first_payment()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SupplementAsync(order, 5.20m);

        await PublishAsync(Dispatched(order));
        await PublishAsync(Closed(order));

        (await RowsAsync(order)).ShouldBe(["0|Captured|42.1000", "1|Authorised|5.2000"]);
        Keys("/capture").ShouldBe([$"capture:{order}"]);
        Keys("/void").ShouldBe([$"void:{order}-1"]);
        (await StagedAsync(nameof(PaymentCaptured))).ShouldBe(1);
    }

    [Fact]
    public async Task A_supplement_applied_after_the_despatch_is_captured_then()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SupplementAsync(order, 5.20m);
        await PublishAsync(Dispatched(order));

        await PublishAsync(Amended(order, 47.30m));

        (await RowsAsync(order)).ShouldBe(["0|Captured|42.1000", "1|Captured|5.2000"]);
        Keys("/capture").ShouldBe([$"capture:{order}", $"capture:{order}-1"]);
    }

    [Fact]
    public async Task A_cancellation_releases_both_payments()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SupplementAsync(order, 5.20m);

        await PublishAsync(Cancelled(order));

        Keys("/void").ShouldBe([$"void:{order}", $"void:{order}-1"], ignoreOrder: true);
        (await StagedAsync(nameof(PaymentRefunded))).ShouldBe(2);
    }

    [Fact]
    public async Task A_supplement_waiting_on_its_customer_is_read_by_its_sequence()
    {
        Guid customer = Guid.CreateVersion7();
        Guid order = await AuthorisedAsync(42.10m, customer);

        // The simulator asks the customer to open a page for a start whose amount ends 03.
        await SupplementAsync(order, 5.03m);

        using HttpClient client = As(customer);
        PaymentActionView? action = await client.GetFromJsonAsync<PaymentActionView>(
            $"/v1/payments/{order}/action?sequence=1",
            TestContext.Current.CancellationToken);
        action.ShouldNotBeNull().Value.ShouldEndWith($"{order}-1");

        (await client.GetAsync($"/v1/payments/{order}/action", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound, "the first payment has its answer");

        using HttpClient another = As(Guid.CreateVersion7());
        (await another.GetAsync($"/v1/payments/{order}/action?sequence=1", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_operator_reads_every_payment_of_the_order_and_which_of_them_a_refund_returns()
    {
        Guid order = await AuthorisedAsync(42.10m);
        await SupplementAsync(order, 5.20m);
        await PublishAsync(Closed(order));

        using HttpClient client = As(Guid.CreateVersion7());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, PaymentsPermissions.Admin);
        PaymentView view = (await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();

        view.Intent.ShouldNotBeNull().Amount.ShouldBe(42.10m);
        view.Intent.Sequence.ShouldBe(0);
        IntentView supplement = view.Supplements.ShouldHaveSingleItem();
        supplement.Sequence.ShouldBe(1);
        supplement.Amount.ShouldBe(5.20m);
        view.Refunds.ShouldHaveSingleItem().Sequence.ShouldBe(1);
    }

    private async Task<Guid> AuthorisedAsync(decimal amount, Guid? customer = null)
    {
        Guid order = Guid.CreateVersion7();
        await PublishAsync(Placed(order, amount, customer ?? Guid.CreateVersion7()));
        await SendAsync(new AuthorisePayment(order, amount, "EUR"));
        return order;
    }

    /// <summary>The acceptance first, which the command would otherwise wait out a redelivery for.</summary>
    private async Task SupplementAsync(Guid order, decimal amount)
    {
        await PublishAsync(Accepted(order, amount));
        await SendAsync(new AuthoriseSupplementaryPayment(order, 1, amount, "EUR"));
    }

    private async Task SendAsync<T>(T message, Guid? messageId = null)
        where T : class
    {
        Guid id = messageId ?? Guid.CreateVersion7();

        // IBus rather than a resolved ISendEndpointProvider: the registered provider is scoped.
        ISendEndpointProvider sender = fixture.Factory.Services.GetRequiredService<IBus>();
        ISendEndpoint endpoint = await sender.GetSendEndpoint(new Uri($"queue:{MessagingRegistration.CommandsQueue}"));
        await endpoint.Send(message, c => c.MessageId = id, TestContext.Current.CancellationToken);

        await DrainedAsync(id);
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

        await DrainedAsync(message.MessageId);
    }

    /// <summary>Waits for the inbox row, written after the handler's command has committed (§9.5).</summary>
    private async Task DrainedAsync(Guid message)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;

        while ((await fixture.InboxAsync(message)).Count != 1)
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, $"message {message} was not consumed");
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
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

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.Contains(type, StringComparison.Ordinal));

    private string[] StartKeys() => Keys("/v2/payments");

    private string[] Keys(string path) =>
    [
        .. fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path!.EndsWith(path, StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].ShouldHaveSingleItem())
    ];

    private HttpClient As(Guid user)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ToString());
        return client;
    }

    private static OrderPlaced Placed(Guid order, decimal total, Guid customer) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        CustomerId = customer,
        TotalAmount = total,
        AuthorisationAmount = total,
        Currency = "EUR",
        Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, total)],
        ErasedUnder = []
    };

    private static OrderAmendmentAccepted Accepted(Guid order, decimal supplement) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        ProposalId = Guid.CreateVersion7(),
        TotalAmount = 42.10m + supplement,
        Currency = "EUR",
        SupplementAmount = supplement,
        SupplementSequence = 1
    };

    private static OrderAmended Amended(Guid order, decimal total) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        Revision = 1,
        TotalAmount = total,
        Currency = "EUR",
        SupplementSequence = 1,
        Lines = []
    };

    private static OrderAmendmentClosed Closed(Guid order) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        ProposalId = Guid.CreateVersion7(),
        Outcome = "withdrawn",
        SupplementSequence = 1
    };

    private static ShipmentDispatched Dispatched(Guid order) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order,
        TrackingNumber = "TRK-1"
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
}
