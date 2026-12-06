using System.Net;
using System.Text;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-249's provider side against the real ingress: what it signs, Payments' own adapter verifies.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ProviderSideIngressTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Authorising_a_waiting_start_authorises_the_intent_it_left_pending()
    {
        using WireMockServer simulator = WireMockServer.Start(
            new WireMockServerSettings { Urls = ["http://127.0.0.1:0"], StartAdminInterface = true });
        simulator.ReadStaticMappings(SimulatorMappings.Directory());
        using HttpClient toSimulator = new() { BaseAddress = new Uri(simulator.Urls[0] + "/") };
        using HttpClient toPayments = fixture.Factory.CreateClient();

        using (HttpRequestMessage start = new(HttpMethod.Post, "v2/payments"))
        {
            start.Content = new StringContent(
                "{\"orderId\":\"o\",\"payerId\":\"p\",\"amountMinor\":4203,\"currency\":\"EUR\"}",
                Encoding.UTF8,
                "application/json");
            start.Headers.Add("Idempotency-Key", "ingress1");
            (await toSimulator.SendAsync(start, Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        Guid order = await SeedPendingAsync("psp_03_ingress1");

        ProviderSide side = new(
            toSimulator,
            toPayments,
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret);
        (await SimulatorCommand.RunAsync(
                side,
                new CommandLine(ProviderSide.Authorised, null, null),
                TextWriter.Null,
                TextWriter.Null,
                Ct))
            .ShouldBe(SimulatorCommand.Taken);

        (await fixture.ScalarAsync<string>(
                "SELECT Value = Status FROM payments.PaymentIntents WHERE OrderId = {0}",
                order))
            .ShouldBe("Authorised");
    }

    [Fact]
    public async Task Settling_an_accepted_refund_settles_the_refund_Payments_holds_under_that_id()
    {
        // ADR-258: the id the adapter sent is the one the console signs, so Payments finds its own row by it.
        using WireMockServer simulator = WireMockServer.Start(
            new WireMockServerSettings { Urls = ["http://127.0.0.1:0"], StartAdminInterface = true });
        simulator.ReadStaticMappings(SimulatorMappings.Directory());
        using HttpClient toSimulator = new() { BaseAddress = new Uri(simulator.Urls[0] + "/") };
        using HttpClient toPayments = fixture.Factory.CreateClient();
        Guid refund = Guid.CreateVersion7();

        using (HttpRequestMessage asked = new(HttpMethod.Post, "v2/payments/psp_06_08ingress/refunds"))
        {
            asked.Content = new StringContent(
                $"{{\"refundId\":\"{refund}\",\"amountMinor\":1000,\"currency\":\"EUR\",\"reason\":\"goodwill\"}}",
                Encoding.UTF8,
                "application/json");
            asked.Headers.Add("Idempotency-Key", $"refund:{refund}");
            (await toSimulator.SendAsync(asked, Ct)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        Guid order = await SeedAcceptedRefundAsync("psp_06_08ingress", refund);

        ProviderSide side = new(
            toSimulator,
            toPayments,
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret);
        (await SimulatorCommand.RunAsync(
                side,
                new CommandLine(ProviderSide.RefundSucceeded, null, null),
                TextWriter.Null,
                TextWriter.Null,
                Ct))
            .ShouldBe(SimulatorCommand.Taken);

        (await fixture.ScalarAsync<string>(
                "SELECT Value = Status FROM payments.Refunds WHERE OrderId = {0} AND RefundId = {1}",
                order,
                refund))
            .ShouldBe("Succeeded");
    }

    // A captured payment and the refund of part of it its provider only accepted.
    private async Task<Guid> SeedAcceptedRefundAsync(string reference, Guid refund)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CapturedAmount, CapturedAt)
            VALUES
                ({0}, 'Captured', 42.10, 'EUR', 'default', {1}, SYSDATETIMEOFFSET(), 42.10, SYSDATETIMEOFFSET());
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt)
            VALUES ({2}, {0}, 'Refund', 'Accepted', N'goodwill', {1}, 10.00, 'EUR', SYSDATETIMEOFFSET());
            """,
            order,
            reference,
            refund);

        return order;
    }

    // An order and its intent as Start's answer left them, waiting on the customer, for the start's money.
    private async Task<Guid> SeedPendingAsync(string reference)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.03, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt)
            VALUES
                ({0}, 'Pending', 42.03, 'EUR', 'default', {2}, 'redirect', N'https://pay.invalid/1',
                 DATEADD(MINUTE, 15, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            reference);

        return order;
    }
}
