using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Domain;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Shouldly;
using Xunit;
using MessagingRegistration = Ordering.Infrastructure.Messaging.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>A picking service outside the platform, on the broker account the shipped example declares (ADR-338).
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutsidePickingTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Customer = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private Uri _broker = null!;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _broker = await fixture.ImportBrokerAccountAsync("outside-picking.json");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task It_amends_a_confirmed_order_and_then_marks_it_packed()
    {
        (Guid orderId, Guid lineId) = await SeedConfirmedOrderAsync();

        await RunAsync(async picking =>
        {
            Guid amendment = await SendAsync(
                picking,
                new AmendOrder(orderId, Guid.CreateVersion7(), [new LineQuantity(lineId, 1.95m)]));
            await HandledAsync(amendment);
            Guid packing = await SendAsync(picking, new MarkOrderPacked(orderId));
            await HandledAsync(packing);
        });

        (await fixture.ScalarAsync<decimal>("SELECT Value = Quantity FROM ordering.OrderLines WHERE Id = {0}", lineId))
            .ShouldBe(1.95m);
        (await StatusAsync(orderId)).ShouldBe(nameof(OrderStatus.Packed));
    }

    [Fact]
    public async Task It_ends_an_order_nothing_of_which_was_found()
    {
        (Guid orderId, _) = await SeedConfirmedOrderAsync();

        await RunAsync(async picking => await HandledAsync(await SendAsync(picking, new CancelUnfilledOrder(orderId))));

        (await StatusAsync(orderId)).ShouldBe(nameof(OrderStatus.Cancelled));
        string cancelled = (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker &&
                r.MessageType.Contains(nameof(OrderCancelled), StringComparison.Ordinal))
            .ShouldHaveSingleItem()
            .Payload;
        cancelled.ShouldContain($"\"Reason\":\"{CancelReasons.OutOfStock}\"");
        cancelled.ShouldContain($"\"Origin\":\"{CancelOrigins.Workflow}\"", Case.Sensitive, "its buyer is told why");
    }

    [Fact]
    public async Task It_ends_an_order_amended_since_it_decided_only_once_it_has_followed_the_amendment()
    {
        (Guid orderId, Guid lineId) = await SeedConfirmedOrderAsync();

        await RunAsync(async picking =>
        {
            await HandledAsync(await SendAsync(
                picking,
                new AmendOrder(orderId, Guid.CreateVersion7(), [new LineQuantity(lineId, 1.95m)])));

            await HandledAsync(await SendAsync(picking, new CancelUnfilledOrder(orderId) { Revision = 0 }));
            (await StatusAsync(orderId)).ShouldBe(nameof(OrderStatus.Confirmed), "it decided on an older order");

            await HandledAsync(await SendAsync(picking, new CancelUnfilledOrder(orderId) { Revision = 1 }));
        });

        (await StatusAsync(orderId)).ShouldBe(nameof(OrderStatus.Cancelled));
    }

    [Fact]
    public async Task A_command_of_the_sagas_sent_to_its_queue_is_parked_unread()
    {
        (Guid orderId, _) = await SeedConfirmedOrderAsync();

        await RunAsync(async picking =>
        {
            await SendAsync(picking, new CancelOrder(orderId, CancelReasons.StockTimeout));

            await EventuallyAsync(
                async () => await fixture.QueueDepthAsync($"{MessagingRegistration.PickingCommandsQueue}_skipped") > 0,
                "the endpoint has no consumer for it");
        });

        (await StatusAsync(orderId)).ShouldBe(nameof(OrderStatus.Confirmed), "nothing cancelled it");
    }

    [Fact]
    public async Task The_queue_takes_the_picking_commands_and_no_other_message()
    {
        string[] sources = await fixture.BindingsAsync(MessagingRegistration.PickingCommandsQueue);

        sources
            .Where(source => source.Contains(':', StringComparison.Ordinal))
            .ShouldBe(
                [
                    "Common.Contracts.Ordering.V2:AmendOrder",
                    "Common.Contracts.Ordering.V2:CancelUnfilledOrder",
                    "Common.Contracts.Ordering.V2:MarkOrderPacked"
                ],
                ignoreOrder: true,
                "an outside account writes here, so whatever the endpoint takes an outside service may send");
    }

    [Fact]
    public async Task The_broker_refuses_it_the_queue_the_saga_sends_to()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ConnectionFactory factory = new() { Uri = _broker };
        await using IConnection connection = await factory.CreateConnectionAsync(ct);
        await using IChannel channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true),
            ct);

        // No MassTransit between, which would retry a refusal for ever.
        OperationInterruptedException refused = await Should.ThrowAsync<OperationInterruptedException>(
            async () => await channel.BasicPublishAsync(
                MessagingRegistration.CommandsQueue,
                string.Empty,
                ReadOnlyMemory<byte>.Empty,
                ct));

        refused.ShutdownReason.ShouldNotBeNull();
        ((int)refused.ShutdownReason.ReplyCode).ShouldBe(Constants.AccessRefused);
        refused.ShutdownReason.ReplyText.ShouldContain("write access");
    }

    private async Task RunAsync(Func<IBus, Task> body)
    {
        IBusControl picking = Bus.Factory.CreateUsingRabbitMq(cfg => cfg.Host(_broker));
        await BoundedBus.StartAsync(picking);
        try
        {
            await body(picking);
        }
        finally
        {
            await BoundedBus.StopAsync(picking);
        }
    }

    private static async Task<Guid> SendAsync<T>(IBus picking, T command)
        where T : class
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ISendEndpoint ordering = await picking.GetSendEndpoint(
            new Uri($"exchange:{MessagingRegistration.PickingCommandsQueue}"));
        Guid messageId = Guid.CreateVersion7();
        await ordering.Send(command, c => c.MessageId = messageId, ct);

        return messageId;
    }

    private Task HandledAsync(Guid messageId) =>
        EventuallyAsync(
            async () => (await fixture.InboxAsync(messageId))
                .Any(row => row.Endpoint == MessagingRegistration.PickingCommandsQueue),
            "the inbox row is written once the command's handler has returned");

    private Task<string> StatusAsync(Guid orderId) =>
        fixture.ScalarAsync<string>("SELECT Value = Status FROM ordering.Orders WHERE Id = {0}", orderId);

    /// <summary>Confirmed in process and not packed, as with the packing step the host's configuration leaves off.
    /// </summary>
    private async Task<(Guid OrderId, Guid LineId)> SeedConfirmedOrderAsync()
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        Order order = Order.Place(
            new CustomerId(Customer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m)],
            "EUR",
            [],
            DateTimeOffset.UtcNow);
        order.ConfirmStock(DateTimeOffset.UtcNow);
        order.ConfirmPayment(PaymentReference.Of("psp-outside-picking"), DateTimeOffset.UtcNow);
        order.ClearDomainEvents();

        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return (order.Id.Value, order.Lines.Single().Id.Value);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> holds, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        while (!await holds())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"Not within {DeliveryBudget}: {because}.");

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }
    }
}
