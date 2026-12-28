using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Contracts.Payments.V1;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Payments.Api.Endpoints;
using Payments.Application.Admin.GetPayment;
using Payments.Application.Provider;
using Payments.Domain.Refunds;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using WireMock.RequestBuilders;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>ADR-258's refund over a real engine, broker and the simulator: both wires and both settlements.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RefundEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long a sent message is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_refund_of_everything_taken_succeeds_and_publishes_PaymentRefunded_under_its_id()
    {
        Guid order = await SeedCapturedAsync("psp_r_full");
        Guid refund = Guid.CreateVersion7();
        using HttpClient client = Admin();

        PaymentView view = await RefundedAsync(
            client,
            order,
            new RefundPaymentRequest(refund, 42.10m, "EUR", "goods_returned"));

        RefundView row = view.Refunds.ShouldHaveSingleItem();
        row.RefundId.ShouldBe(refund);
        row.Kind.ShouldBe("Refund");
        row.Status.ShouldBe("Succeeded");
        row.Amount.ShouldBe(42.10m);
        row.Reason.ShouldBe("goods_returned");
        row.SettledAt.ShouldNotBeNull();
        view.Intent!.Status.ShouldBe("Captured", "ADR-258: fully refunded is no status of the intent");

        using JsonDocument payload = JsonDocument.Parse(
            (await StagedAsync(nameof(PaymentRefunded))).ShouldHaveSingleItem().Payload);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.OrderId)).GetGuid().ShouldBe(order);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.RefundId)).GetGuid().ShouldBe(refund);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.Amount)).GetRawText().ShouldBe("42.10");

        fixture.Provider.LogEntries
            .Single(e => e.RequestMessage!.Path!.EndsWith("/refunds", StringComparison.Ordinal))
            .RequestMessage!.Headers!["Idempotency-Key"]
            .ShouldHaveSingleItem()
            .ShouldBe($"refund:{refund}");
    }

    [Fact]
    public async Task The_same_refund_asked_again_is_a_replay_and_never_a_second_refund()
    {
        Guid order = await SeedCapturedAsync("psp_r_again");
        RefundPaymentRequest request = new(Guid.CreateVersion7(), 10m, "EUR", "goodwill");
        using HttpClient client = Admin();

        await RefundedAsync(client, order, request);
        PaymentView again = await RefundedAsync(client, order, request with { Reason = "worded_anew" });

        again.Refunds.ShouldHaveSingleItem().Reason.ShouldBe("goodwill");
        RefundCalls().ShouldBe(1);
        (await StagedAsync(nameof(PaymentRefunded))).Count.ShouldBe(1);

        // The id names that refund and no other.
        (await CodeAsync(client, order, request with { Amount = 11m })).ShouldBe("payment.refund.id_in_use");
        RefundCalls().ShouldBe(1);
    }

    [Fact]
    public async Task Refunds_in_part_add_up_to_what_was_taken_and_no_further()
    {
        Guid order = await SeedCapturedAsync("psp_r_parts");
        using HttpClient client = Admin();

        await RefundedAsync(client, order, new RefundPaymentRequest(Guid.CreateVersion7(), 30m, "EUR", "goodwill"));
        PaymentView view = await RefundedAsync(
            client,
            order,
            new RefundPaymentRequest(Guid.CreateVersion7(), 12.10m, "EUR", "goods_returned"));

        view.Refunds.Select(r => r.Amount).ShouldBe([30m, 12.10m]);
        (await StagedAsync(nameof(PaymentRefunded))).Count.ShouldBe(2, "one for each refund, with its own amount");

        (await CodeAsync(client, order, new RefundPaymentRequest(Guid.CreateVersion7(), 0.01m, "EUR", "goodwill")))
            .ShouldBe("payment.refund.above_refundable");
        RefundCalls().ShouldBe(2, "a refund above what is left reaches no provider");
    }

    [Fact]
    public async Task A_refund_no_payment_can_give_is_refused_under_a_stable_code_and_calls_nobody()
    {
        Guid held = await SeedAsync("psp_r_held", "Authorised", captured: null);
        Guid taken = await SeedCapturedAsync("psp_r_taken");
        using HttpClient client = Admin();

        (await CodeAsync(client, held, new RefundPaymentRequest(Guid.CreateVersion7(), 1m, "EUR", "goodwill")))
            .ShouldBe("payment.refund.nothing_captured");
        (await CodeAsync(client, Guid.CreateVersion7(), new RefundPaymentRequest(Guid.NewGuid(), 1m, "EUR", "x")))
            .ShouldBe("payment.refund.nothing_captured", "an order Payments never heard of holds nothing either");
        (await CodeAsync(client, taken, new RefundPaymentRequest(Guid.CreateVersion7(), 1m, "USD", "goodwill")))
            .ShouldBe("payment.refund.currency_mismatch");
        (await CodeAsync(client, taken, new RefundPaymentRequest(Guid.CreateVersion7(), 42.11m, "EUR", "goodwill")))
            .ShouldBe("payment.refund.above_refundable");

        RefundCalls().ShouldBe(0);
        (await RefundRowsAsync(taken)).ShouldBe(0);
    }

    [Fact]
    public async Task A_refund_in_part_is_refused_where_the_channel_returns_only_the_whole()
    {
        Guid order = await SeedCapturedAsync("psp_r_whole");
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/capabilities").UsingGet())
            .AtPriority(1)
            .RespondWith(WireMock.ResponseBuilders.Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(
                    "{\"holdBeforeCapture\":true,\"partialCapture\":true,\"partialRefund\":false,\"void\":true," +
                    "\"readByKey\":true}"));
        using HttpClient client = Admin();

        (await CodeAsync(client, order, new RefundPaymentRequest(Guid.CreateVersion7(), 10m, "EUR", "goodwill")))
            .ShouldBe("payment.refund.partial_unsupported");
        RefundCalls().ShouldBe(0);

        // The whole of it asks no channel what it can do.
        await RefundedAsync(client, order, new RefundPaymentRequest(Guid.CreateVersion7(), 42.10m, "EUR", "goodwill"));
        RefundCalls().ShouldBe(1);
    }

    [Theory]
    [InlineData(0, "EUR", "goodwill")]
    [InlineData(-1, "EUR", "goodwill")]
    [InlineData(1.001, "EUR", "goodwill")]
    [InlineData(1, "eur", "goodwill")]
    [InlineData(1, "EUR", "")]
    public async Task A_refund_that_is_no_refund_is_a_400_before_any_handler(
        double amount,
        string currency,
        string reason)
    {
        Guid order = await SeedCapturedAsync("psp_r_bad");
        using HttpClient client = Admin();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/v1/payments/{order}/refunds",
            new RefundPaymentRequest(Guid.CreateVersion7(), (decimal)amount, currency, reason),
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        RefundCalls().ShouldBe(0);
    }

    [Fact]
    public async Task Without_the_permission_it_answers_403()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/v1/payments/{Guid.CreateVersion7()}/refunds",
            new RefundPaymentRequest(Guid.CreateVersion7(), 1m, "EUR", "goodwill"),
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_refund_the_provider_only_accepts_waits_and_its_notification_settles_it_once()
    {
        // The simulator only accepts a refund of a payment whose reference begins psp_08_.
        Guid order = await SeedCapturedAsync("psp_08_wait");
        Guid refund = Guid.CreateVersion7();
        using HttpClient client = Admin();

        PaymentView asked = await RefundedAsync(
            client,
            order,
            new RefundPaymentRequest(refund, 12.50m, "EUR", "goodwill"));

        asked.Refunds.ShouldHaveSingleItem().Status.ShouldBe("Accepted");
        asked.Refunds[0].SettledAt.ShouldBeNull();
        (await StagedAsync(nameof(PaymentRefunded))).ShouldBeEmpty("ADR-258: the event waits for the money");
        (await NextCheckAsync(order)).ShouldNotBeNull("the loop settles it where no notification does");

        (await ReportAsync("evt_r_1", "psp_08_wait", ProviderNotification.RefundSucceeded, 1250, refund))
            .ShouldBe(HttpStatusCode.NoContent);
        (await ReportAsync("evt_r_2", "psp_08_wait", ProviderNotification.RefundSucceeded, 1250, refund))
            .ShouldBe(HttpStatusCode.NoContent);

        PaymentView settled = (await client.GetFromJsonAsync<PaymentView>($"/v1/payments/{order}", Ct))!;
        settled.Refunds.ShouldHaveSingleItem().Status.ShouldBe("Succeeded");
        (await NextCheckAsync(order)).ShouldBeNull("nothing more is awaited");

        using JsonDocument payload = JsonDocument.Parse(
            (await StagedAsync(nameof(PaymentRefunded))).ShouldHaveSingleItem().Payload);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.RefundId)).GetGuid().ShouldBe(refund);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.Amount)).GetRawText().ShouldBe("12.50");
    }

    [Fact]
    public async Task A_refunds_lines_wait_with_it_and_are_published_with_its_channel_once_it_settles()
    {
        Guid order = await SeedCapturedAsync("psp_08_lines");
        RefundLine line = new(Guid.CreateVersion7(), 1.5m, 12.50m);
        RefundPaymentRequest request = new(Guid.CreateVersion7(), 12.50m, "EUR", "goods_returned", [line]);
        using HttpClient client = Admin();

        PaymentView asked = await RefundedAsync(client, order, request);
        asked.Refunds.ShouldHaveSingleItem().Lines.ShouldNotBeNull().ShouldBe([line]);

        // Read back from the table, where a figure has the column's scale and the retry's has its own.
        await RefundedAsync(client, order, request);
        (await CodeAsync(client, order, request with { Lines = null })).ShouldBe("payment.refund.id_in_use");

        (await ReportAsync("evt_r_l", "psp_08_lines", ProviderNotification.RefundSucceeded, 1250, request.RefundId))
            .ShouldBe(HttpStatusCode.NoContent);

        using JsonDocument payload = JsonDocument.Parse(
            (await StagedAsync(nameof(PaymentRefunded))).ShouldHaveSingleItem().Payload);
        payload.RootElement.GetProperty(nameof(PaymentRefunded.Channel)).GetString().ShouldBe("default");
        JsonElement published =
            payload.RootElement.GetProperty(nameof(PaymentRefunded.Lines)).EnumerateArray().ShouldHaveSingleItem();
        published.GetProperty(nameof(RefundedLine.LineId)).GetGuid().ShouldBe(line.LineId);
        published.GetProperty(nameof(RefundedLine.Quantity)).GetDecimal().ShouldBe(1.5m);
        published.GetProperty(nameof(RefundedLine.Amount)).GetRawText().ShouldBe("12.50");
    }

    [Fact]
    public async Task A_refund_reported_failed_is_published_for_a_person_and_its_money_is_refundable_again()
    {
        Guid order = await SeedCapturedAsync("psp_08_fail");
        Guid refund = Guid.CreateVersion7();
        using HttpClient client = Admin();
        await RefundedAsync(client, order, new RefundPaymentRequest(refund, 42.10m, "EUR", "goodwill"));

        (await ReportAsync("evt_r_3", "psp_08_fail", ProviderNotification.RefundFailed, 4210, refund))
            .ShouldBe(HttpStatusCode.NoContent);

        using JsonDocument payload = JsonDocument.Parse(
            (await StagedAsync(nameof(PaymentRefundFailed))).ShouldHaveSingleItem().Payload);
        payload.RootElement.GetProperty(nameof(PaymentRefundFailed.OrderId)).GetGuid().ShouldBe(order);
        payload.RootElement.GetProperty(nameof(PaymentRefundFailed.RefundId)).GetGuid().ShouldBe(refund);
        payload.RootElement.GetProperty(nameof(PaymentRefundFailed.Reason)).GetString().ShouldBe("refund_failed");
        (await StagedAsync(nameof(PaymentRefunded))).ShouldBeEmpty();

        // Under a new id: the failed one's would replay its first answer for ever.
        PaymentView view = await RefundedAsync(
            client,
            order,
            new RefundPaymentRequest(Guid.CreateVersion7(), 42.10m, "EUR", "goodwill"));
        view.Refunds.Select(r => r.Status).ShouldBe(["Failed", "Accepted"]);
    }

    [Fact]
    public async Task A_refund_the_provider_declines_is_kept_as_failed_and_published_for_a_person()
    {
        // The simulator declines a refund of a payment whose reference begins psp_06_09.
        Guid order = await SeedCapturedAsync("psp_06_09_no");
        using HttpClient client = Admin();

        PaymentView view = await RefundedAsync(
            client,
            order,
            new RefundPaymentRequest(Guid.CreateVersion7(), 42.10m, "EUR", "goodwill"));

        RefundView row = view.Refunds.ShouldHaveSingleItem();
        row.Status.ShouldBe("Failed");
        row.FailureReason.ShouldBe("refund_window_closed");
        (await StagedAsync(nameof(PaymentRefundFailed))).Count.ShouldBe(1);
        (await NextCheckAsync(order)).ShouldBeNull();
    }

    [Fact]
    [UnrecordedRedelivery(typeof(RefundPayment))]
    public async Task A_command_redelivered_without_its_inbox_row_is_acknowledged_without_a_second_refund()
    {
        Guid order = await SeedCapturedAsync("psp_r_bus");
        RefundPayment refund = new(order, Guid.CreateVersion7(), 20m, "EUR", "goods_returned");
        Guid command = Guid.CreateVersion7();
        await SendAsync(refund, command);

        // The row a crash after the command's commit would never have written (§9.5).
        await fixture.ForgetInboxAsync(command, MessagingRegistration.CommandsQueue);
        await SendAsync(refund, command);

        (await RefundRowsAsync(order)).ShouldBe(1, "the refund's own row is the answer");
        RefundCalls().ShouldBe(1, "one refund");
        (await StagedAsync(nameof(PaymentRefunded))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_commit_that_fails_after_the_refund_is_retried_under_the_same_id()
    {
        // ADR-258: the provider is asked inside the unit, so its retry asks again and the id makes that a replay.
        Guid order = await SeedCapturedAsync("psp_r_commit");
        Guid refund = Guid.CreateVersion7();
        using CommitFault fault = fixture.FailNextCommit();
        using HttpClient client = Admin();

        await RefundedAsync(client, order, new RefundPaymentRequest(refund, 42.10m, "EUR", "goodwill"));

        fault.Fired.ShouldBeTrue("the unit reached its commit with the refund asked for");
        RefundCalls().ShouldBe(2, "the retried unit asks again");
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path!.EndsWith("/refunds", StringComparison.Ordinal))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .Distinct()
            .ShouldBe([$"refund:{refund}"]);
        (await RefundRowsAsync(order)).ShouldBe(1);
        (await StagedAsync(nameof(PaymentRefunded))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_keeps_the_operator_who_asked_first()
    {
        Guid order = await SeedCapturedAsync("psp_r_operator");
        Guid caller = Guid.CreateVersion7();
        RefundPaymentRequest request = new(Guid.CreateVersion7(), 10m, "EUR", "goodwill");
        using HttpClient client = Admin(caller);
        using HttpClient other = Admin();

        await RefundedAsync(client, order, request);
        await RefundedAsync(other, order, request);

        (await fixture.ScalarAsync<Guid>("SELECT Value = RequestedBy FROM payments.Refunds WHERE OrderId = {0}", order))
            .ShouldBe(caller);
    }

    private HttpClient Admin(Guid? caller = null)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, (caller ?? Guid.CreateVersion7()).ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, PaymentsPermissions.Admin);

        return client;
    }

    private static async Task<PaymentView> RefundedAsync(HttpClient client, Guid order, RefundPaymentRequest request)
    {
        using HttpResponseMessage response =
            await client.PostAsJsonAsync($"/v1/payments/{order}/refunds", request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<PaymentView>(Ct))!;
    }

    /// <summary>The stable code of a refund refused as unprocessable (§10.5).</summary>
    private static async Task<string?> CodeAsync(HttpClient client, Guid order, RefundPaymentRequest request)
    {
        using HttpResponseMessage response =
            await client.PostAsJsonAsync($"/v1/payments/{order}/refunds", request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return problem.RootElement.GetProperty("code").GetString();
    }

    /// <summary>A signed report on one refund, as the payment's channel would send it.</summary>
    private async Task<HttpStatusCode> ReportAsync(
        string eventId,
        string reference,
        string kind,
        long minor,
        Guid refund)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = NotificationSigner.Request(
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret,
            NotificationSigner.Body(eventId, reference, kind, minor, extra: $"\"refundId\":\"{refund}\""));
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        return response.StatusCode;
    }

    /// <summary>Sends and waits for the inbox row under the transport id (§9.5).</summary>
    private async Task SendAsync<T>(T message, Guid id)
        where T : class
    {
        // IBus rather than a resolved ISendEndpointProvider: the registered provider is scoped.
        ISendEndpointProvider sender = fixture.Factory.Services.GetRequiredService<IBus>();
        ISendEndpoint endpoint = await sender.GetSendEndpoint(new Uri($"queue:{MessagingRegistration.CommandsQueue}"));

        await endpoint.Send(message, c => c.MessageId = id, Ct);

        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        budget.CancelAfter(DeliveryBudget);

        while ((await fixture.InboxAsync(id)).Count != 1)
            await Task.Delay(TimeSpan.FromMilliseconds(100), budget.Token);
    }

    private async Task<IReadOnlyList<OutboxMessage>> StagedAsync(string type) =>
        [.. (await fixture.OutboxAsync()).Where(r => r.MessageType.EndsWith("." + type, StringComparison.Ordinal))];

    private int RefundCalls() =>
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Path!.EndsWith("/refunds", StringComparison.Ordinal));

    private Task<int> RefundRowsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    private Task<string?> NextCheckAsync(Guid order) =>
        fixture.ScalarAsync<string?>(
            "SELECT Value = (SELECT CONVERT(varchar(40), NextCheckAt) FROM payments.PaymentIntents " +
            "WHERE OrderId = {0})",
            order);

    private Task<Guid> SeedCapturedAsync(string reference) => SeedAsync(reference, "Captured", 42.10m);

    /// <summary>An order and its intent as a capture, or an authorisation, left them: no check owed.</summary>
    private async Task<Guid> SeedAsync(string reference, string status, decimal? captured)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CapturedAmount, CapturedAt)
            VALUES (
                {0}, {1}, 42.10, 'EUR', 'default', {2}, SYSDATETIMEOFFSET(),
                CASE WHEN {1} = 'Captured' THEN {3} END,
                CASE WHEN {1} = 'Captured' THEN SYSDATETIMEOFFSET() END);
            """,
            order,
            status,
            reference,
            captured ?? 0m);

        return order;
    }
}
