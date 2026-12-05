using System.Net;
using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.Domain.Notifications;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-241's ingress against its own repeat and against a cancellation, on a real engine's locks.</summary>
/// <remarks>ADR-241: the log is asked after the order's lock is taken; these catch it moving.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class NotificationRaceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const int Rounds = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Two_deliveries_of_one_event_at_once_publish_one_verdict()
    {
        using HttpClient client = fixture.Factory.CreateClient();

        for (int round = 0; round < Rounds; round++)
        {
            string reference = $"psp_race_a{round}";
            string eventId = $"evt_a{round}";
            await SeedPendingAsync(reference);
            string body = NotificationSigner.Body(eventId, reference, ProviderNotification.Authorised);

            HttpStatusCode[] answers = await Task.WhenAll(PostAsync(client, body), PostAsync(client, body));

            answers.ShouldAllBe(a => a == HttpStatusCode.NoContent, $"round {round}");
            (await LogRowsAsync(eventId)).ShouldBe(1, $"round {round}: one row for one event");
        }

        (await StagedAsync("PaymentAuthorised")).ShouldBe(Rounds, "one verdict a round, however the two interleaved");
    }

    [Fact]
    public async Task A_notification_and_a_cancellation_at_once_publish_exactly_one_verdict()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        int authorisedFirst = 0;

        for (int round = 0; round < Rounds; round++)
        {
            string reference = $"psp_race_b{round}";
            string eventId = $"evt_b{round}";
            Guid order = await SeedPendingAsync(reference);
            string body = NotificationSigner.Body(eventId, reference, ProviderNotification.Authorised);

            Task<HttpStatusCode> notified = PostAsync(client, body);
            Task cancelled = CancelAsync(order);
            await Task.WhenAll(notified, cancelled);

            (await notified).ShouldBe(HttpStatusCode.NoContent, $"round {round}");

            string status = await StatusAsync(order);
            string outcome = await OutcomeAsync(eventId);
            if (status == "Authorised")
            {
                // The notification won: the cancellation found an authorisation and released it.
                outcome.ShouldBe(NotificationOutcomes.Applied, $"round {round}");
                (await RefundsAsync(order)).ShouldBe(1, $"round {round}: the authorisation was voided");
                authorisedFirst++;
            }
            else
            {
                // The cancellation won: its decline is the verdict, and the payment is reported for review.
                status.ShouldBe("Cancelled", $"round {round}");
                outcome.ShouldBe(NotificationOutcomes.Late, $"round {round}");
                (await RefundsAsync(order)).ShouldBe(0, $"round {round}");
            }
        }

        // One verdict an order, whichever it was; a late payment adds its report and no second verdict.
        int authorised = await StagedAsync("PaymentAuthorised");
        int declined = await StagedAsync("PaymentDeclined");
        authorised.ShouldBe(authorisedFirst);
        declined.ShouldBe(Rounds - authorisedFirst);
        (await StagedAsync("PaymentReportedAfterCancellation")).ShouldBe(Rounds - authorisedFirst);
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string body)
    {
        using HttpRequestMessage request = NotificationSigner.Request(
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret,
            body);
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        return response.StatusCode;
    }

    /// <summary>The cancellation's command through the host's own pipeline, and so under a consume's locks.</summary>
    private async Task CancelAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result result = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new RecordOrderCancelledCommand(order, DateTimeOffset.UtcNow), Ct);

        result.IsSuccess.ShouldBeTrue();
    }

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.EndsWith(type, StringComparison.Ordinal));

    private Task<int> LogRowsAsync(string eventId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM payments.PaymentNotifications WHERE EventId = {0}",
            eventId);

    private Task<string> OutcomeAsync(string eventId) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Outcome FROM payments.PaymentNotifications WHERE EventId = {0}",
            eventId);

    private Task<string> StatusAsync(Guid order) =>
        fixture.ScalarAsync<string>("SELECT Value = Status FROM payments.PaymentIntents WHERE OrderId = {0}", order);

    private Task<int> RefundsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    /// <summary>An order and its intent as Start's answer left them, waiting on the customer.</summary>
    private async Task<Guid> SeedPendingAsync(string reference)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt)
            VALUES
                ({0}, 'Pending', 42.10, 'EUR', 'default', {2}, 'redirect', N'https://pay.invalid/1',
                 DATEADD(MINUTE, 15, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            reference);

        return order;
    }
}
