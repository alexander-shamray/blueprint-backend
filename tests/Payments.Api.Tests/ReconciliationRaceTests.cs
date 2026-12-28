using System.Net;
using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ReconcilePayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-252's answer against a notification, a cancellation and itself, on a real engine's locks.</summary>
/// <remarks>ADR-252: the answer is applied after the order's lock is taken; these catch it moving.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class ReconciliationRaceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const int Rounds = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_reconciliation_and_a_notification_at_once_publish_one_verdict()
    {
        using HttpClient client = fixture.Factory.CreateClient();

        for (int round = 0; round < Rounds; round++)
        {
            string reference = $"psp_rec_a{round}";
            Guid order = await SeedPendingAsync(reference);
            string body = NotificationSigner.Body($"evt_rec_a{round}", reference, ProviderNotification.Authorised);

            Task<HttpStatusCode> notified = PostAsync(client, body);
            Task<string> reconciled = ReconcileAsync(order, reference);
            await Task.WhenAll(notified, reconciled);

            (await notified).ShouldBe(HttpStatusCode.NoContent, $"round {round}");
            (await reconciled).ShouldBeOneOf(ReconciliationOutcomes.Settled, ReconciliationOutcomes.Stale);
            (await StatusAsync(order)).ShouldBe("Authorised", $"round {round}");
        }

        (await StagedAsync("PaymentAuthorised")).ShouldBe(Rounds, "one verdict a round, whichever of the two won");
    }

    [Fact]
    public async Task A_reconciliation_and_a_cancellation_at_once_publish_exactly_one_verdict()
    {
        int authorisedFirst = 0;

        for (int round = 0; round < Rounds; round++)
        {
            string reference = $"psp_rec_b{round}";
            Guid order = await SeedPendingAsync(reference);

            Task<string> reconciled = ReconcileAsync(order, reference);
            Task cancelled = CancelAsync(order);
            await Task.WhenAll(reconciled, cancelled);

            if (await StatusAsync(order) == "Authorised")
            {
                // The answer won: the cancellation found an authorisation and released it.
                (await reconciled).ShouldBe(ReconciliationOutcomes.Settled, $"round {round}");
                (await RefundsAsync(order)).ShouldBe(1, $"round {round}: the authorisation was voided");
                authorisedFirst++;
            }
            else
            {
                // The cancellation won: its decline is the verdict, and the payment is reported for review and
                // returned (ADR-255).
                (await StatusAsync(order)).ShouldBe("Cancelled", $"round {round}");
                (await reconciled).ShouldBe(ReconciliationOutcomes.Returned, $"round {round}");
                (await RefundsAsync(order)).ShouldBe(0, $"round {round}");
            }

            (await NextCheckAsync(order)).ShouldBe(0, $"round {round}: either way no check is owed any more");
        }

        // One verdict an order, whichever it was; a late payment adds its report and no second verdict.
        (await StagedAsync("PaymentAuthorised")).ShouldBe(authorisedFirst);
        (await StagedAsync("PaymentDeclined")).ShouldBe(Rounds - authorisedFirst);
        (await StagedAsync("PaymentReportedAfterCancellation")).ShouldBe(Rounds - authorisedFirst);
    }

    [Fact]
    public async Task Two_reconciliations_of_one_payment_at_once_publish_one_verdict()
    {
        for (int round = 0; round < Rounds; round++)
        {
            string reference = $"psp_rec_c{round}";
            Guid order = await SeedPendingAsync(reference);

            string[] outcomes = await Task.WhenAll(ReconcileAsync(order, reference), ReconcileAsync(order, reference));

            string[] expected = [ReconciliationOutcomes.Settled, ReconciliationOutcomes.Stale];
            outcomes.ShouldBe(expected, ignoreOrder: true, $"round {round}");
        }

        (await StagedAsync("PaymentAuthorised")).ShouldBe(Rounds, "one verdict a round, however the two interleaved");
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

    /// <summary>The loop's command through the host's own pipeline, as the worker dispatches it.</summary>
    private async Task<string> ReconcileAsync(Guid order, string reference)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result<string> result = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(
                new ReconcilePaymentCommand(
                    PaymentIntentId.First(new OrderId(order)),
                    PaymentsApiFactory.Channel,
                    reference,
                    42.10m,
                    "EUR",
                    false,
                    Guid.NewGuid(),
                    null),
                Ct);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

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

    private Task<string> StatusAsync(Guid order) =>
        fixture.ScalarAsync<string>("SELECT Value = Status FROM payments.PaymentIntents WHERE OrderId = {0}", order);

    private Task<int> NextCheckAsync(Guid order) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(NextCheckAt) FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);

    private Task<int> RefundsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    /// <summary>An order and its intent as Start's answer left them: waiting on the customer, owed a check.</summary>
    private async Task<Guid> SeedPendingAsync(string reference)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt, NextCheckAt)
            VALUES
                ({0}, 'Pending', 42.10, 'EUR', 'default', {2}, 'redirect', N'https://pay.invalid/1',
                 DATEADD(MINUTE, 15, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            reference);

        return order;
    }
}
