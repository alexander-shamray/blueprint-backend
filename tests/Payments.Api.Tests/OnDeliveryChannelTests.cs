using System.Net;
using Common.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Intents.AuthorisePayment;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using Xunit;
using ProviderRegistration = Payments.Infrastructure.Provider.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>ADR-271's channel through a host that defaults to it: from opening to each ending at the door.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OnDeliveryChannelTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Secret = PaymentsApiFactory.LocalNotificationSecret;
    private const string Cash = "cash";

    private WebApplicationFactory<Program> _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _host = fixture.DeriveHost(builder => builder
            .UseSetting(ProviderRegistration.DefaultChannelKey, Cash)
            .UseSetting(ProviderRegistration.KindKey(Cash), ProviderRegistration.OnDeliveryKind)
            .UseSetting(ProviderRegistration.NotificationSecretKey(Cash), Secret));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task An_order_goes_ahead_with_nothing_held_and_is_captured_when_its_money_is_reported()
    {
        Guid order = await OpenedAsync();

        (await ColumnAsync(order, "Status")).ShouldBe("OnDelivery");
        (await ColumnAsync(order, "Reference")).ShouldBe(order.ToString(), "what whoever collects it already knows");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);

        await DispatchAsync(new TakeCaptureCommand(PaymentIntentId.First(new OrderId(order)), null, null));
        (await ColumnAsync(order, "Status")).ShouldBe("OnDelivery", "a dispatch takes nothing");

        (await ReportAsync("evt_1", order, ProviderNotification.Captured, 4210)).ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(0);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Applied);
        fixture.Provider.LogEntries.ShouldBeEmpty("no provider is dialled");
    }

    [Fact]
    public async Task A_short_payment_is_captured_for_what_was_collected_and_reported_for_a_person()
    {
        Guid order = await OpenedAsync();

        (await ReportAsync("evt_1", order, ProviderNotification.Captured, 3000)).ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "CONVERT(varchar(30), CapturedAmount)")).ShouldBe("30.0000");
        (await ColumnAsync(order, "CaptureFailureReason")).ShouldBe("collected_short");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(1);
    }

    [Fact]
    public async Task Money_collected_above_an_amended_total_is_left_to_a_person_by_a_later_despatch()
    {
        Guid order = await OpenedAsync();
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentOrders SET TotalAmount = 39.60, Revision = 2 WHERE OrderId = {0}",
            order);
        await ReportAsync("evt_1", order, ProviderNotification.Captured, 4210);

        await DispatchAsync(new TakeCaptureCommand(PaymentIntentId.First(new OrderId(order)), null, null));

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await RefundsAsync(order)).ShouldBe(0);
    }

    [Fact]
    public async Task A_refused_payment_is_reported_once_and_may_still_be_collected()
    {
        Guid order = await OpenedAsync();

        await ReportAsync("evt_1", order, ProviderNotification.Declined, 0);
        await ReportAsync("evt_2", order, ProviderNotification.Declined, 0);

        (await ColumnAsync(order, "Status")).ShouldBe("OnDelivery");
        (await ColumnAsync(order, "CaptureFailureReason")).ShouldBe("refused_on_delivery");
        (await StagedAsync("PaymentCaptureFailed")).ShouldBe(1);
        (await OutcomeAsync("evt_2")).ShouldBe(NotificationOutcomes.Repeat);

        await ReportAsync("evt_3", order, ProviderNotification.Captured, 4210);

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
    }

    [Fact]
    public async Task A_cancelled_order_returns_nothing_and_money_collected_after_it_is_reported()
    {
        Guid order = await OpenedAsync();

        await DispatchAsync(new RecordOrderCancelledCommand(order, DateTimeOffset.UtcNow));
        (await RefundsAsync(order)).ShouldBe(0);

        await ReportAsync("evt_1", order, ProviderNotification.Captured, 4210);

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await StagedAsync("PaymentReportedAfterCancellation")).ShouldBe(1);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Late);
    }

    [Fact]
    public async Task A_refund_waits_for_the_report_that_a_person_made_it()
    {
        Guid order = await OpenedAsync();
        await ReportAsync("evt_1", order, ProviderNotification.Captured, 4210);
        Guid refund = Guid.CreateVersion7();

        await DispatchAsync(new RefundPaymentCommand(order, refund, 42.10m, "EUR", "goods_returned"));

        (await StatusAsync(refund)).ShouldBe("Accepted");
        (await ColumnAsync(order, "CONVERT(varchar(40), NextCheckAt)")).ShouldBeNull("there is nobody to ask");
        (await StagedAsync("PaymentRefunded")).ShouldBe(0);

        await ReportAsync("evt_2", order, ProviderNotification.RefundSucceeded, 4210, $"\"refundId\":\"{refund}\"");

        (await StatusAsync(refund)).ShouldBe("Succeeded");
        (await StagedAsync("PaymentRefunded")).ShouldBe(1);
    }

    private async Task<Guid> OpenedAsync()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET())
            """,
            order,
            Guid.CreateVersion7());

        await DispatchAsync(new AuthorisePaymentCommand(order, 42.10m, "EUR"));
        return order;
    }

    private async Task DispatchAsync<TResult>(ICommand<TResult> command)
        where TResult : Result
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        TResult result = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct);

        result.IsSuccess.ShouldBeTrue();
    }

    private async Task<HttpStatusCode> ReportAsync(
        string eventId,
        Guid order,
        string kind,
        long amountMinor,
        string? extra = null)
    {
        using HttpClient client = _host.CreateClient();
        using HttpRequestMessage request = NotificationSigner.Request(
            Cash,
            Secret,
            NotificationSigner.Body(eventId, order.ToString(), kind, amountMinor, extra: extra));
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        return response.StatusCode;
    }

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.EndsWith(type, StringComparison.Ordinal));

    private Task<string?> ColumnAsync(Guid order, string column) =>
        fixture.ScalarAsync<string?>(
            $"SELECT Value = CAST({column} AS nvarchar(2048)) FROM payments.PaymentIntents WHERE OrderId = {{0}}",
            order);

    private Task<string> OutcomeAsync(string eventId) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Outcome FROM payments.PaymentNotifications WHERE EventId = {0}",
            eventId);

    private Task<int> RefundsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {0}", order);

    private Task<string> StatusAsync(Guid refund) =>
        fixture.ScalarAsync<string>("SELECT Value = Status FROM payments.Refunds WHERE RefundId = {0}", refund);
}
