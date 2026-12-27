using System.Net;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-258's refund against a second refund, a cancellation and its two settlements, on real locks.</summary>
/// <remarks>ADR-258: what is refundable is read after the order's lock is taken; these catch it moving.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class RefundRaceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const int Rounds = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Two_refunds_at_once_that_together_exceed_what_was_taken_return_only_one_of_them()
    {
        for (int round = 0; round < Rounds; round++)
        {
            Guid order = await SeedCapturedAsync($"psp_ref_a{round}");

            Result[] results = await Task.WhenAll(
                RefundAsync(order, Guid.CreateVersion7(), 30m),
                RefundAsync(order, Guid.CreateVersion7(), 30m));

            results.Count(r => r.IsSuccess).ShouldBe(1, $"round {round}");
            results.Single(r => r.IsFailure).Error.ShouldBe(RefundErrors.AboveRefundable, $"round {round}");
            (await RefundedAsync(order)).ShouldBe(30m, $"round {round}");
        }

        Calls("/refunds").ShouldBe(Rounds, "the second of each pair read what the first left and asked nobody");
        (await StagedAsync("PaymentRefunded")).ShouldBe(Rounds);
    }

    [Fact]
    public async Task One_refund_asked_twice_at_once_makes_one_call_and_publishes_one_PaymentRefunded()
    {
        for (int round = 0; round < Rounds; round++)
        {
            Guid order = await SeedCapturedAsync($"psp_ref_b{round}");
            Guid refund = Guid.CreateVersion7();

            // The bus's delivery and an operator's retry, for the same refund.
            Result[] results = await Task.WhenAll(RefundAsync(order, refund, 30m), RefundAsync(order, refund, 30m));

            results.ShouldAllBe(r => r.IsSuccess, $"round {round}");
            (await RowsAsync(order)).ShouldBe(1, $"round {round}");
        }

        Calls("/refunds").ShouldBe(Rounds);
        (await StagedAsync("PaymentRefunded")).ShouldBe(Rounds, "one a round, however the two interleaved");
    }

    [Fact]
    public async Task A_refund_and_a_cancellation_at_once_return_what_was_taken_and_never_more()
    {
        int refundedFirst = 0;

        for (int round = 0; round < Rounds; round++)
        {
            Guid order = await SeedCapturedAsync($"psp_ref_c{round}");

            Task<Result> refunded = RefundAsync(order, Guid.CreateVersion7(), 10m);
            Task cancelled = CancelAsync(order);
            await Task.WhenAll(refunded, cancelled);

            if ((await refunded).IsSuccess)
            {
                // The refund won: the cancellation returned the rest under its own id.
                (await RowsAsync(order)).ShouldBe(2, $"round {round}");
                refundedFirst++;
            }
            else
            {
                // The cancellation won and returned everything, so nothing was left to refund.
                (await refunded).Error.ShouldBe(RefundErrors.AboveRefundable, $"round {round}");
                (await RowsAsync(order)).ShouldBe(1, $"round {round}");
            }

            (await RefundedAsync(order)).ShouldBe(42.10m, $"round {round}: all of it, once");
        }

        Calls("/refunds").ShouldBe(Rounds + refundedFirst);
        (await StagedAsync("PaymentRefunded")).ShouldBe(Rounds + refundedFirst, "one for each refund that was made");
    }

    [Fact]
    public async Task A_refunds_notification_and_the_loops_read_at_once_settle_it_once()
    {
        using HttpClient client = fixture.Factory.CreateClient();

        for (int round = 0; round < Rounds; round++)
        {
            // The simulator only accepts a refund of a payment whose reference begins psp_08_.
            string reference = $"psp_08_ref_d{round}";
            Guid order = await SeedCapturedAsync(reference);
            Guid refund = Guid.CreateVersion7();
            (await RefundAsync(order, refund, 12.50m)).IsSuccess.ShouldBeTrue($"round {round}");

            string body = NotificationSigner.Body(
                $"evt_ref_d{round}",
                reference,
                ProviderNotification.RefundSucceeded,
                1250,
                extra: $"\"refundId\":\"{refund}\"");
            ProviderPayment read = new(
                reference,
                ProviderPayment.Captured,
                42.10m,
                42.10m,
                "EUR",
                [new ProviderRefund(refund, ProviderRefund.Succeeded, 12.50m)]);

            Task<HttpStatusCode> notified = PostAsync(client, body);
            Task<Result<string>> checkedOn = CheckAsync(order, reference, read);
            await Task.WhenAll(notified, checkedOn);

            (await notified).ShouldBe(HttpStatusCode.NoContent, $"round {round}");
            (await checkedOn).Value.ShouldBeOneOf(ReconciliationOutcomes.Settled, ReconciliationOutcomes.Stale);
            (await fixture.ScalarAsync<string>(
                    "SELECT Value = Status FROM payments.Refunds WHERE RefundId = {0}",
                    refund))
                .ShouldBe("Succeeded", $"round {round}");
            (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(NextCheckAt) FROM payments.PaymentIntents WHERE OrderId = {0}",
                order))
                .ShouldBe(0, $"round {round}: nothing more is awaited");
        }

        (await StagedAsync("PaymentRefunded")).ShouldBe(Rounds, "one a round, whichever of the two won");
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

    /// <summary>The command through the host's own pipeline, as the consumer and the route dispatch it.</summary>
    private async Task<Result> RefundAsync(Guid order, Guid refund, decimal amount)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new RefundPaymentCommand(order, refund, amount, "EUR", "goodwill"), Ct);
    }

    /// <summary>The unit the reconciliation loop applies a provider's read in.</summary>
    private async Task<Result<string>> CheckAsync(Guid order, string reference, ProviderPayment read)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(
                new ApplyProviderStatusCommand(
                    PaymentIntentId.First(new OrderId(order)),
                    reference,
                    read,
                    Closing: false),
                Ct);
    }

    private async Task CancelAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        await new OrderCancelledHandler(scope.ServiceProvider.GetRequiredService<IDispatcher>()).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                CustomerId = Guid.CreateVersion7(),
                Reason = CancelReasons.CustomerRequest
            },
            Ct);
    }

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.EndsWith("." + type, StringComparison.Ordinal));

    private int Calls(string suffix) =>
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Path!.EndsWith(suffix, StringComparison.Ordinal));

    private Task<int> RowsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    /// <summary>What the order's refunds return between them, the failed ones apart.</summary>
    private Task<decimal> RefundedAsync(Guid order) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = COALESCE(SUM(Amount), 0) FROM payments.Refunds WHERE OrderId = {0} AND Status <> 'Failed'",
            order);

    /// <summary>An order and its intent as a capture left them: money taken, no check owed.</summary>
    private async Task<Guid> SeedCapturedAsync(string reference)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CapturedAmount, CapturedAt)
            VALUES ({0}, 'Captured', 42.10, 'EUR', 'default', {2}, SYSDATETIMEOFFSET(), 42.10, SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            reference);

        return order;
    }
}
