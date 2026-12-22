using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Shipping.V1;
using Inventory.Application.Reservations.Amend;
using Inventory.Application.Reservations.Fulfil;
using Inventory.Application.Reservations.Integration;
using Inventory.Application.Reservations.ReleaseStock;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Shouldly;
using Xunit;

namespace Inventory.Application.Tests;

/// <summary>The integration handlers against a recording dispatcher, since each is one dispatch.</summary>
public class IntegrationHandlerTests
{
    [Fact]
    public async Task A_cancellation_dispatches_a_system_release()
    {
        var dispatcher = new RecordingDispatcher();
        var order = Guid.CreateVersion7();

        await new OrderCancelledHandler(dispatcher).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                CustomerId = Guid.CreateVersion7(),
                Reason = CancelReasons.CustomerRequest
            },
            CancellationToken.None);

        ReleaseStockCommand command = dispatcher.Commands.OfType<ReleaseStockCommand>().ShouldHaveSingleItem();
        command.OrderId.ShouldBe(order);
        command.Origin.ShouldBe(CommandOrigin.System);
    }

    [Fact]
    public async Task A_despatch_dispatches_a_fulfilment()
    {
        var dispatcher = new RecordingDispatcher();
        var order = Guid.CreateVersion7();

        await new ShipmentDispatchedHandler(dispatcher).HandleAsync(
            new ShipmentDispatched
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                TrackingNumber = "TRACK-1"
            },
            CancellationToken.None);

        FulfilReservationCommand command =
            dispatcher.Commands.OfType<FulfilReservationCommand>().ShouldHaveSingleItem();
        command.OrderId.ShouldBe(order);
    }

    [Fact]
    public async Task An_amendment_dispatches_one_line_per_product_at_its_revision()
    {
        var dispatcher = new RecordingDispatcher();
        var order = Guid.CreateVersion7();
        var replaced = Guid.CreateVersion7();
        var kept = Guid.CreateVersion7();
        var before = Guid.CreateVersion7();
        var now = Guid.CreateVersion7();

        await new OrderAmendedHandler(dispatcher).HandleAsync(
            new OrderAmended
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                Revision = 3,
                TotalAmount = 10m,
                Currency = "GBP",
                Lines =
                [
                    new AmendedLine(Guid.CreateVersion7(), replaced, "kg", 1m, 0m, 2m) { LocationId = before },
                    new AmendedLine(Guid.CreateVersion7(), kept, "each", 2m, 1m, 3m),
                    new AmendedLine(Guid.CreateVersion7(), replaced, "kg", 0.5m, 0.5m, 2m) { LocationId = now }
                ]
            },
            CancellationToken.None);

        AmendReservationCommand command =
            dispatcher.Commands.OfType<AmendReservationCommand>().ShouldHaveSingleItem();
        command.OrderId.ShouldBe(order);
        command.Revision.ShouldBe(3);
        command.Lines.ShouldBe(
            [
                new ReservationLine(new ProductId(replaced), 0.5m, new LocationId(now)),
                new ReservationLine(new ProductId(kept), 1m)
            ],
            ignoreOrder: true,
            "a product on two lines is held once, at their sum and where the line with a quantity is");
    }

    private sealed class RecordingDispatcher : IDispatcher
    {
        public List<object> Commands { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Commands.Add(command);
            return Task.FromResult(default(TResult)!);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("neither handler under test queries anything");
    }
}
