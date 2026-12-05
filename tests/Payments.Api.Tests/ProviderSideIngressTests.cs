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
