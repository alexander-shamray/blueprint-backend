using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Shipping.V1;
using Exchange.Application.Flows;
using Exchange.Application.Sales.RecordOrderCancelled;
using Exchange.Application.Sales.RecordOrderPacked;
using Exchange.Application.Sales.RecordShipmentDelivered;
using Shouldly;
using Xunit;

namespace Exchange.Application.Tests;

/// <summary>A deployment that names no connector keeps nothing of what is sold (ADR-370).</summary>
public sealed class SaleEventHandlerTests
{
    private readonly CountingDispatcher _dispatcher = new();

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    public async Task An_event_is_recorded_only_where_there_is_somebody_to_tell(bool on, int recorded)
    {
        ExchangeSwitch exchange = new(on);
        Guid order = Guid.CreateVersion7();
        CancellationToken ct = TestContext.Current.CancellationToken;

        await new OrderPackedHandler(_dispatcher, exchange).HandleAsync(
            new OrderPacked
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                Revision = 0,
                TotalAmount = 1m,
                Currency = "EUR",
                Lines = [new PackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1m, 1m, 1m)],
                ErasedUnder = []
            },
            ct);
        await new OrderCancelledHandler(_dispatcher, exchange).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                CustomerId = Guid.CreateVersion7(),
                Reason = "changed-mind"
            },
            ct);
        await new ShipmentDeliveredHandler(_dispatcher, exchange).HandleAsync(
            new ShipmentDelivered
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                TrackingNumber = "T-1"
            },
            ct);

        _dispatcher.Sent.ShouldBe(recorded);
    }

    private sealed class CountingDispatcher : IDispatcher
    {
        public int Sent { get; private set; }

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent++;
            return Task.FromResult((TResult)(object)Result.Success());
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
