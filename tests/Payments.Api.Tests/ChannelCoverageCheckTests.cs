using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Infrastructure.Provider;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary><see cref="ChannelCoverageCheck"/> over the fixture's database; its host configures one channel.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ChannelCoverageCheckTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Names_each_channel_an_open_intent_names_that_the_host_does_not_configure_once()
    {
        await IntentAsync("Pending", "retired");
        await IntentAsync("Authorised", "retired");
        await IntentAsync("Authorised", "moved");
        await IntentAsync("Captured", "kept");
        await IntentAsync("OnDelivery", "collected");
        await IntentAsync("Authorised", PaymentsApiFactory.Channel);

        (await Check().UnconfiguredAsync(TestContext.Current.CancellationToken))
            .ShouldBe(["collected", "kept", "moved", "retired"]);
    }

    [Fact]
    public async Task Names_the_channel_of_an_unreturned_payment_whose_refund_is_still_asked_about()
    {
        // The reconciliation loop calls that channel until the accepted refund settles (ADR-258).
        await IntentAsync("Unreturned", "idle");
        Guid order = await IntentAsync("Unreturned", "retired");
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt)
            VALUES
                (NEWID(), {0}, 'Refund', 'Accepted', N'one_step_unsupported', 'psp_v', 1.00, 'EUR',
                 SYSDATETIMEOFFSET())
            """,
            order);

        (await Check().UnconfiguredAsync(TestContext.Current.CancellationToken)).ShouldBe(["retired"]);
    }

    [Fact]
    public async Task Names_the_channel_of_a_cancelled_payment_still_to_be_checked()
    {
        // The loop asks that channel until it knows no money is held for the cancelled order (ADR-252).
        Guid order = await IntentAsync("Cancelled", "retired");
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET NextCheckAt = SYSDATETIMEOFFSET() WHERE OrderId = {0}",
            order);

        (await Check().UnconfiguredAsync(TestContext.Current.CancellationToken)).ShouldBe(["retired"]);
    }

    [Fact]
    public async Task Ignores_a_channel_only_closed_intents_name()
    {
        // No provider is called again for a declined or cancelled payment, so its channel may go.
        await IntentAsync("Declined", "retired");
        await IntentAsync("Cancelled", "retired");

        (await Check().UnconfiguredAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Ignores_an_authorised_intent_already_voided()
    {
        // A void leaves the intent authorised; its refund row is what stops a cancellation calling again.
        Guid order = await IntentAsync("Authorised", "retired");
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
            VALUES
                ({0}, {0}, 'Void', 'Succeeded', N'order_cancelled', 'psp_v', 1.00, 'EUR', SYSDATETIMEOFFSET(),
                 SYSDATETIMEOFFSET())
            """,
            order);

        (await Check().UnconfiguredAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Names_a_captured_intents_channel_even_once_it_was_refunded()
    {
        // ADR-258: a refund may be asked of a captured payment for as long as it stands, whatever went back.
        Guid order = await IntentAsync("Captured", "retired");
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
            VALUES
                (NEWID(), {0}, 'Refund', 'Succeeded', N'goodwill', 'psp_v', 1.00, 'EUR', SYSDATETIMEOFFSET(),
                 SYSDATETIMEOFFSET())
            """,
            order);

        (await Check().UnconfiguredAsync(TestContext.Current.CancellationToken)).ShouldBe(["retired"]);
    }

    [Fact]
    public async Task Logs_each_unconfigured_channel_when_the_host_starts()
    {
        await IntentAsync("Authorised", "retired");
        ChannelCoverageCheck check = Check();

        await check.StartAsync(TestContext.Current.CancellationToken);
        await check.ExecuteTask!;

        fixture.CapturedLogs.Everything
            .ShouldContain(line => line.Contains("channel retired", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_database_it_cannot_read_is_logged_and_does_not_fault_the_service()
    {
        // §13.5 stops the host on a background service's escaped exception, so a failed read must not escape.
        ChannelCoverageCheck check = new(
            new ThrowingScopes(),
            fixture.Factory.Services.GetRequiredService<IPaymentChannels>(),
            fixture.Factory.Services.GetRequiredService<ILogger<ChannelCoverageCheck>>());

        await check.StartAsync(TestContext.Current.CancellationToken);
        await check.ExecuteTask!;

        check.ExecuteTask.IsCompletedSuccessfully.ShouldBeTrue();
        fixture.CapturedLogs.Everything
            .ShouldContain(line => line.Contains("could not be checked", StringComparison.Ordinal));
    }

    // A fresh instance, since the host's ran at its start, before this test's rows.
    private ChannelCoverageCheck Check() =>
        ActivatorUtilities.CreateInstance<ChannelCoverageCheck>(fixture.Factory.Services);

    private async Task<Guid> IntentAsync(string status, string channel)
    {
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, CreatedAt)
            VALUES ({0}, {1}, 1.00, 'EUR', {2}, SYSDATETIMEOFFSET())
            """,
            order,
            status,
            channel);

        return order;
    }

    /// <summary>Fails as a spent retry strategy does, with a type that is no database exception.</summary>
    private sealed class ThrowingScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new TimeoutException("No database.");
    }
}
