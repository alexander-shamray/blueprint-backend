// Removed with: Ordering
using System.Text.Json;
using BffReplay;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Receipts.V1;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Messaging;
using Web.Bff.Orders;
using Xunit;
using MessagingRegistration = Web.Bff.Messaging.DependencyInjection;

namespace Web.Bff.Tests;

/// <summary>The BFF's row in §3.2 over a real broker and the real tables, as the narrow account runs them.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class BffOrderEventsTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private const string Account = "bff-svc";

    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The grant the broker is imported from, read where it is owned.</summary>
    private static (string Configure, string Write, string Read) ImportedGrant(string user)
    {
        using JsonDocument definitions = JsonDocument.Parse(
            File.ReadAllText(RepositoryFile.Locate("deploy/compose/rabbitmq/definitions.json")));
        JsonElement grant = definitions.RootElement
            .GetProperty("permissions")
            .EnumerateArray()
            .Single(p => p.GetProperty("user").GetString() == user && p.GetProperty("vhost").GetString() == "/");

        return (
            grant.GetProperty("configure").GetString()!,
            grant.GetProperty("write").GetString()!,
            grant.GetProperty("read").GetString()!);
    }

    [Fact]
    public async Task The_narrow_account_binds_every_event_in_the_bff_row_to_one_of_the_projection_s_queues()
    {
        // Healthy first, since an endpoint declares its bindings as it starts, and a refused bind never starts.
        BusHealthStatus health = await fixture.Factory.Services
            .GetRequiredService<IBusControl>()
            .WaitForHealthStatus(BusHealthStatus.Healthy, BffServiceFixture.StepDeadline);
        health.ShouldBe(BusHealthStatus.Healthy, "a refused exchange.bind closes the channel and the endpoint with it");

        Dictionary<string, string[]> bindings = [];
        foreach (string queue in Replay.Queues)
            bindings[queue] = await fixture.BindingsAsync(queue);

        foreach (Type consumed in MessagingRegistrationTests.Consumed)
        {
            string exchange = $"{consumed.Namespace}:{consumed.Name}";
            string queue = ReplayedEvents.QueueOf(consumed);
            bindings[queue]
                .ShouldContain(exchange, $"{exchange} is in the BFF's Consumes cell and is not bound to {queue}");
            bindings.Where(b => b.Key != queue)
                .ShouldAllBe(b => !b.Value.Contains(exchange), $"{exchange} is delivered to {queue} alone");
        }

        // Named, since an earlier release's replicas read the events queue and would skip each of these (ADR-283).
        ReplayedEvents.QueueOf(typeof(OrderPacked)).ShouldBe(MessagingRegistration.PackingsQueue);
        foreach (Type proposal in new[]
        {
            typeof(OrderAmendmentProposed),
            typeof(OrderAmendmentAccepted),
            typeof(OrderAmendmentClosed),
            typeof(OrderPriceHoldExtended),
            typeof(OrderPriceProposed),
            typeof(OrderPriceProposalClosed),
            typeof(OrderRepriced)
        })
        {
            ReplayedEvents.QueueOf(proposal).ShouldBe(MessagingRegistration.AmendmentsQueue);
        }

        ReplayedEvents.QueueOf(typeof(ReceiptIssued)).ShouldBe(MessagingRegistration.ReceiptsQueue);
    }

    [Fact]
    public async Task The_narrow_account_binds_the_erasure_request_to_its_own_queue()
    {
        BusHealthStatus health = await fixture.Factory.Services
            .GetRequiredService<IBusControl>()
            .WaitForHealthStatus(BusHealthStatus.Healthy, BffServiceFixture.StepDeadline);
        health.ShouldBe(BusHealthStatus.Healthy, "a refused exchange.bind closes the channel and the endpoint with it");

        (await fixture.BindingsAsync(MessagingRegistration.PrivacyQueue))
            .ShouldContain("Common.Contracts.Privacy.V1:PersonalDataDeleteRequested");
        (await fixture.BindingsAsync(MessagingRegistration.PrivacyQueue))
            .ShouldContain("Common.Contracts.Privacy.V1:PersonalDataDeleteClosed");
        (await fixture.BindingsAsync(MessagingRegistration.EventsQueue))
            .ShouldNotContain("Common.Contracts.Privacy.V1:PersonalDataDeleteRequested", "it has a queue of its own");
        (await fixture.BindingsAsync(MessagingRegistration.EventsQueue))
            .ShouldNotContain("Common.Contracts.Privacy.V1:PersonalDataDeleteClosed", "it has a queue of its own");
    }

    [Fact]
    public async Task The_narrow_account_binds_the_renames_to_their_own_queue()
    {
        BusHealthStatus health = await fixture.Factory.Services
            .GetRequiredService<IBusControl>()
            .WaitForHealthStatus(BusHealthStatus.Healthy, BffServiceFixture.StepDeadline);
        health.ShouldBe(BusHealthStatus.Healthy, "a refused exchange.bind closes the channel and the endpoint with it");

        (await fixture.BindingsAsync(MessagingRegistration.ProductNamesQueue))
            .ShouldContain("Common.Contracts.Catalog.V1:ProductRenamed");
        (await fixture.BindingsAsync(MessagingRegistration.EventsQueue))
            .ShouldNotContain(
                "Common.Contracts.Catalog.V1:ProductRenamed",
                "an earlier release's replicas read that queue and would skip it (ADR-283)");
    }

    [Fact]
    public async Task The_account_holds_exactly_the_grant_definitions_json_ships()
    {
        (string configure, string write, string read) = await fixture.BrokerPermissionsAsync(Account);

        (configure, write, read).ShouldBe(ImportedGrant(Account));
        write.ShouldNotContain("Common", Case.Sensitive, "ADR-036: nothing to publish, so no contract to write");
    }

    [Fact]
    public async Task An_order_s_events_through_the_queue_make_the_row_section_10_7_describes()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();

        await fixture.DeliverAsync(OrderEvents.Published(OrderEvents.Lamp, "Walnut desk lamp", At.AddDays(-30)));
        await fixture.DeliverAsync(OrderEvents.Dispatched(order, At.AddDays(1)));
        await fixture.DeliverAsync(OrderEvents.Authorised(order, At.AddSeconds(5)));
        await fixture.DeliverAsync(OrderEvents.Placed(order, customer, At));
        await fixture.DeliverAsync(OrderEvents.Confirmed(order, customer, At.AddSeconds(7)));
        await fixture.DeliverAsync(OrderEvents.Delivered(order, At.AddDays(2)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CustomerId.ShouldBe(customer);
        row.TrackingNumber.ShouldBe(OrderEvents.TrackingNumber);
        BuyerStatus.Of(
            new OrderSteps(
                row.PlacedAt,
                row.ConfirmedAt,
                row.DispatchedAt,
                row.DeliveredAt,
                row.CancelledAt,
                row.CancelOutcome)).ShouldBe(BuyerStatuses.Delivered);

        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().ProductId.ShouldBe(OrderEvents.Lamp);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = Name FROM bff.Products WHERE ProductId = {0}",
            OrderEvents.Lamp)).ShouldBe("Walnut desk lamp");
    }

    [Fact]
    public async Task A_line_finer_than_any_unit_faults_once_without_climbing_the_retry_ladder()
    {
        FaultCountingObserver observer = new();
        using ConnectHandle handle = fixture.Factory.Services
            .GetRequiredService<IBus>()
            .ConnectConsumeObserver(observer);

        Common.Contracts.Ordering.V2.OrderPlaced placed =
            OrderEvents.Placed(Guid.CreateVersion7(), Guid.CreateVersion7(), At, quantity: 1.2345m);
        await fixture.SendAsync(placed);

        await observer
            .Entered(placed.MessageId)
            .WaitAsync(BffServiceFixture.StepDeadline, TestContext.Current.CancellationToken);

        // Bounded by a deadline the whole ladder outlasts, so a message climbing it times out here, not a slow runner.
        await BffServiceFixture.WaitUntilAsync(() => Task.FromResult(observer.FaultsFor(placed.MessageId) > 0));

        // A message the broker delivered again at once would fault a second time within this wait.
        await Task.Delay(RetryPolicy.MinInterval + TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        observer.FaultsFor(placed.MessageId)
            .ShouldBe(1, "§9.8 sends what no attempt can read to the error queue at once");
    }

    [Fact]
    public async Task A_cancelled_and_refunded_order_reads_its_member_with_the_refund_beside_it()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();

        await fixture.DeliverAsync(OrderEvents.Refunded(order, At.AddMinutes(3)));
        await fixture.DeliverAsync(
            OrderEvents.Cancelled(
                order,
                customer,
                At.AddMinutes(2),
                CancelReasons.PaymentDeclined,
                CancelOrigins.Workflow));
        await fixture.DeliverAsync(OrderEvents.Placed(order, customer, At));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CancelOutcome.ShouldBe(BuyerStatuses.Declined);
        row.RefundedAt.ShouldBe(
            At.AddMinutes(3),
            "a refund is a flag beside the status, never a member of it (E.6.10)");
    }
}
