using System.Net;
using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-257's capture against a cancellation, a second capture and its notification, on real locks.</summary>
/// <remarks>ADR-257: the capture is made after the order's lock is taken; these catch it moving.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class CaptureRaceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const int Rounds = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_capture_and_a_cancellation_at_once_take_the_money_and_return_it_or_never_take_it()
    {
        int capturedFirst = 0;

        for (int round = 0; round < Rounds; round++)
        {
            Guid order = await SeedAuthorisedAsync($"psp_cap_a{round}");

            Task<Result> captured = CaptureAsync(order, null, null);
            Task cancelled = CancelAsync(order);
            await Task.WhenAll(captured, cancelled);

            (await captured).IsSuccess.ShouldBeTrue($"round {round}");

            if (await StatusAsync(order) == "Captured")
            {
                // The capture won: the cancellation found money taken and refunded it.
                (await FailureAsync(order)).ShouldBeNull($"round {round}");
                capturedFirst++;
            }
            else
            {
                // The cancellation won: it voided the authorisation, and the capture found nothing held.
                (await StatusAsync(order)).ShouldBe("Authorised", $"round {round}");
                (await FailureAsync(order)).ShouldBe(CaptureErrors.AuthorisationVoided, $"round {round}");
            }

            (await RefundsAsync(order)).ShouldBe(1, $"round {round}: one void or one refund, never both or neither");
        }

        // A void of what was captured, or a capture of what was voided, would show as a call too many here.
        Calls("/capture").ShouldBe(capturedFirst);
        Calls("/refunds").ShouldBe(capturedFirst);
        Calls("/void").ShouldBe(Rounds - capturedFirst);

        (await StagedAsync("PaymentCaptured")).ShouldBe(capturedFirst);
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(Rounds - capturedFirst);
        (await StagedAsync("PaymentRefunded")).ShouldBe(Rounds);
    }

    [Fact]
    public async Task Two_captures_of_one_payment_at_once_make_one_call_and_publish_one_PaymentCaptured()
    {
        for (int round = 0; round < Rounds; round++)
        {
            Guid order = await SeedAuthorisedAsync($"psp_cap_b{round}");

            // The dispatch's and an adopter's, for the same money.
            Result[] results = await Task.WhenAll(
                CaptureAsync(order, null, null),
                CaptureAsync(order, 42.10m, "EUR"));

            results.ShouldAllBe(r => r.IsSuccess, $"round {round}");
            (await StatusAsync(order)).ShouldBe("Captured", $"round {round}");
        }

        Calls("/capture").ShouldBe(Rounds, "the second of each pair found the intent captured and asked nobody");
        (await StagedAsync("PaymentCaptured")).ShouldBe(Rounds, "one a round, however the two interleaved");
    }

    [Fact]
    public async Task A_capture_and_its_own_notification_at_once_publish_one_PaymentCaptured()
    {
        using HttpClient client = fixture.Factory.CreateClient();

        for (int round = 0; round < Rounds; round++)
        {
            string reference = $"psp_cap_c{round}";
            Guid order = await SeedAuthorisedAsync(reference);
            string body = NotificationSigner.Body($"evt_cap_c{round}", reference, ProviderNotification.Captured);

            Task<HttpStatusCode> notified = PostAsync(client, body);
            Task<Result> captured = CaptureAsync(order, null, null);
            await Task.WhenAll(notified, captured);

            (await notified).ShouldBe(HttpStatusCode.NoContent, $"round {round}");
            (await captured).IsSuccess.ShouldBeTrue($"round {round}");
            (await StatusAsync(order)).ShouldBe("Captured", $"round {round}");
        }

        (await StagedAsync("PaymentCaptured")).ShouldBe(Rounds, "one a round, whichever of the two won");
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

    /// <summary>The command through the host's own pipeline, as either consumer dispatches it.</summary>
    private async Task<Result> CaptureAsync(Guid order, decimal? amount, string? currency)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new CapturePaymentCommand(order, amount, currency), Ct);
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

    private int Calls(string suffix) =>
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Path!.EndsWith(suffix, StringComparison.Ordinal));

    private Task<string> StatusAsync(Guid order) =>
        fixture.ScalarAsync<string>("SELECT Value = Status FROM payments.PaymentIntents WHERE OrderId = {0}", order);

    private Task<string?> FailureAsync(Guid order) =>
        fixture.ScalarAsync<string?>(
            "SELECT Value = CaptureFailureReason FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);

    private Task<int> RefundsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    /// <summary>An order and its intent as an authorisation left them: money held, no check owed.</summary>
    private async Task<Guid> SeedAuthorisedAsync(string reference)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({0}, 'Authorised', 42.10, 'EUR', 'default', {2}, SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            reference);

        return order;
    }
}
