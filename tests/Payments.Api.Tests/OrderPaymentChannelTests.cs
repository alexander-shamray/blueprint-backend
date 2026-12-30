using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Channels.GetPaymentChannels;
using Payments.Application.Intents.AuthorisePayment;
using Payments.Application.Orders.RecordOrderPlaced;
using Payments.TestSupport;
using Shouldly;
using Xunit;
using ProviderRegistration = Payments.Infrastructure.Provider.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>The channel an order names, on a host with two beside its default, one of them not offered: what a client
/// may read, and what becomes of each name.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderPaymentChannelTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Cash = "cash";
    private const string Retiring = "retiring";

    private WebApplicationFactory<Program> _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _host = fixture.DeriveHost(builder => builder
            .UseSetting(ProviderRegistration.KindKey(Cash), ProviderRegistration.OnDeliveryKind)
            .UseSetting(ProviderRegistration.NotificationSecretKey(Cash), PaymentsApiFactory.LocalNotificationSecret)
            .UseSetting(ProviderRegistration.KindKey(Retiring), ProviderRegistration.OnDeliveryKind)
            .UseSetting(
                ProviderRegistration.NotificationSecretKey(Retiring),
                PaymentsApiFactory.LocalNotificationSecret)
            .UseSetting(ProviderRegistration.OfferedKey(Retiring), "false"));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_customer_reads_which_channels_an_order_may_name()
    {
        using HttpClient client = _host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        PaymentChannelView[]? channels =
            await client.GetFromJsonAsync<PaymentChannelView[]>("/v1/payments/channels", Ct);

        channels.ShouldBe(
        [
            new PaymentChannelView(Cash, IsDefault: false, OnDelivery: true),
            new PaymentChannelView("default", IsDefault: true, OnDelivery: false)
        ]);
    }

    [Fact]
    public async Task An_unauthenticated_caller_gets_401()
    {
        using HttpClient client = _host.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/v1/payments/channels", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(Cash, Cash, "OnDelivery", 0)]
    [InlineData(null, "default", "Authorised", 1)]
    [InlineData("nobody", "nobody", "Declined", 0)]
    [InlineData(Retiring, Retiring, "Declined", 0)]
    public async Task An_order_is_paid_through_the_channel_it_names_and_refused_one_not_offered(
        string? named,
        string channel,
        string status,
        int providerCalls)
    {
        Guid order = Guid.CreateVersion7();
        await DispatchAsync(
            new RecordOrderPlacedCommand(
                order,
                Guid.CreateVersion7(),
                42.10m,
                42.10m,
                "EUR",
                DateTimeOffset.UtcNow,
                [],
                named));

        await DispatchAsync(new AuthorisePaymentCommand(order, 42.10m, "EUR"));

        (await ColumnAsync(order, "Channel")).ShouldBe(channel);
        (await ColumnAsync(order, "Status")).ShouldBe(status);
        (await ColumnAsync(order, "ISNULL(DeclineReason, '')"))
            .ShouldBe(status == "Declined" ? "channel_unknown" : "");
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Method == "POST").ShouldBe(providerCalls);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.EndsWith("PaymentDeclined", StringComparison.Ordinal))
            .ShouldBe(status == "Declined" ? 1 : 0, "the saga cancels the order on it");
    }

    private Task<string> ColumnAsync(Guid order, string column) =>
        fixture.ScalarAsync<string>(
            $"SELECT Value = {column} FROM payments.PaymentIntents WHERE OrderId = {{0}}",
            order);

    private async Task DispatchAsync<TResult>(ICommand<TResult> command)
        where TResult : Result
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        TResult result = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct);

        result.IsSuccess.ShouldBeTrue();
    }
}
