using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Common.Application;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§6.6's summary over an unordered, at-least-once lane, and §13.3's counters claimed on its row.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderSummaryProjectionTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Placed = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly ConcurrentQueue<(string Instrument, double Value, string? Tag)> _recorded = new();
    private readonly MeterListener _listener = new();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();

        // The host's own factory, since a meter name is process-wide and other collections run hosts beside it.
        IMeterFactory factory = fixture.Factory.Services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Ordering.Orders" && ReferenceEquals(instrument.Meter.Scope, factory))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
        _listener.Start();
    }

    public ValueTask DisposeAsync()
    {
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_placement_and_a_cancellation_delivered_twice_each_count_once()
    {
        OrderId order = new(Guid.CreateVersion7());

        await ProjectAsync(order, PlacedEvent(order), PlacedEvent(order));
        OrderCancelledDomainEvent cancelled = CancelledEvent(order, Placed.AddMinutes(5));
        await ProjectAsync(order, cancelled, cancelled);

        Recorded("orders.placed").ShouldBe([(1d, "EUR")]);
        Recorded("orders.value").ShouldBe([(19.99d, "EUR")]);
        Recorded("orders.cancelled").ShouldBe([(1d, "payment_timeout")], "§13.3: the tag is the wire code");
        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.Cancelled));
    }

    [Fact]
    public async Task Another_hosts_placement_is_not_this_ones()
    {
        await using ServiceProvider other = new ServiceCollection()
            .AddMetrics()
            .AddSingleton<OrderMetrics>()
            .BuildServiceProvider();
        OrderId order = new(Guid.CreateVersion7());

        other.GetRequiredService<OrderMetrics>().Placed(Money.Of(5m, "USD"));
        await ProjectAsync(order, PlacedEvent(order));

        Recorded("orders.placed").ShouldBe([(1d, "EUR")]);
    }

    [Fact]
    public async Task A_line_taxed_at_the_default_category_is_counted_once_by_why_it_was()
    {
        OrderId order = new(Guid.CreateVersion7());
        ProductId uncategorised = await ProductAsync(null);
        ProductId unrated = await ProductAsync("books");
        ProductId own = await ProductAsync("reduced");
        ProductId namesTheDefault = await ProductAsync("standard");
        OrderPlacedDomainEvent placed = PlacedEvent(order) with
        {
            Lines =
            [
                TaxedLine(uncategorised, "standard"),
                TaxedLine(ProductId.New(), "standard"),
                TaxedLine(unrated, "standard"),
                TaxedLine(own, "reduced"),
                TaxedLine(namesTheDefault, "standard")
            ]
        };

        await ProjectAsync(order, placed, placed);

        Recorded("orders.lines.taxed_by_default").ShouldBe(
            [(2d, OrderMetrics.Uncategorised), (1d, OrderMetrics.Unrated)],
            ignoreOrder: true,
            "ADR-340: a product with no row names no category, and a redelivery counts nothing");
    }

    [Fact]
    public async Task A_line_with_no_tax_counts_nothing_at_the_default()
    {
        OrderId order = new(Guid.CreateVersion7());
        ProductId product = await ProductAsync("books");
        OrderPlacedDomainEvent placed = PlacedEvent(order) with
        {
            Lines =
            [
                new OrderLineSnapshot(OrderLineId.New(), product, 1, Money.Of(9.99m, "EUR")),
                new OrderLineSnapshot(
                    OrderLineId.New(),
                    product,
                    1,
                    Money.Of(10m, "EUR"),
                    Tax: new LineTax(null, 0m, Money.Of(0m, "EUR")))
            ]
        };

        await ProjectAsync(order, placed);

        Recorded("orders.placed").ShouldNotBeEmpty();
        Recorded("orders.lines.taxed_by_default").ShouldBeEmpty("ADR-340: no table, so nothing was defaulted");
    }

    [Fact]
    public async Task A_cancellation_projected_before_its_placement_is_counted_only_once_the_placement_is()
    {
        OrderId order = new(Guid.CreateVersion7());

        await ProjectAsync(order, CancelledEvent(order, Placed.AddMinutes(5)));

        Recorded("orders.cancelled").ShouldBeEmpty("§13.3: cancelled may never exceed placed");
        Recorded("orders.placed").ShouldBeEmpty();

        await ProjectAsync(order, PlacedEvent(order));

        Recorded("orders.placed").ShouldBe([(1d, "EUR")]);
        Recorded("orders.cancelled").ShouldBe([(1d, "payment_timeout")]);
        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.Cancelled), "the later event's status stands");
    }

    [Fact]
    public async Task A_confirmation_projected_after_its_shipment_still_records_the_fulfilment_duration()
    {
        OrderId order = new(Guid.CreateVersion7());
        DateTimeOffset confirmed = Placed.AddMinutes(3);

        await ProjectAsync(order, PlacedEvent(order));
        await ProjectAsync(
            order,
            new OrderShippedDomainEvent(order, Customer(order), TrackingNumber.Of("TRK-1"), Placed.AddHours(2)));
        await ProjectAsync(order, ConfirmedEvent(order, confirmed));
        await ProjectAsync(order, ConfirmedEvent(order, confirmed));

        Recorded("orders.fulfilment.duration").ShouldBe([(180d, null)]);
        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.Shipped), "an older event never moves the status back");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_packing_in_its_confirmations_own_instant_is_the_status_in_either_order(bool packedFirst)
    {
        // With the step off both come from one unit of work and one clock read (ADR-314), and the lane is unordered.
        OrderId order = new(Guid.CreateVersion7());
        DateTimeOffset at = Placed.AddMinutes(3);
        OrderPackedDomainEvent packed = new(
            order,
            Money.Of(19.99m, "EUR"),
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, Money.Of(19.99m, "EUR"))],
            [],
            at);

        await ProjectAsync(order, PlacedEvent(order));
        object[] pair = packedFirst ? [packed, ConfirmedEvent(order, at)] : [ConfirmedEvent(order, at), packed];
        await ProjectAsync(order, pair[0]);
        await ProjectAsync(order, pair[1]);

        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.Packed));
        Recorded("orders.fulfilment.duration").ShouldBe([(180d, null)], "the confirmation's instant is still recorded");
    }

    [Fact]
    public async Task A_transition_a_slower_clock_stamped_still_moves_the_status_and_not_the_last_change()
    {
        // Two replicas' clocks, further apart than the transitions.
        OrderId order = new(Guid.CreateVersion7());

        await ProjectAsync(order, PlacedEvent(order));
        await ProjectAsync(order, ConfirmedEvent(order, Placed.AddMinutes(3)));
        await ProjectAsync(order, CancelledEvent(order, Placed.AddMinutes(2)));

        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.Cancelled));
        (await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = UpdatedAt FROM ordering.OrderSummaries WHERE OrderId = {0}",
            order.Value)).ShouldBe(Placed.AddMinutes(3));
    }

    [Fact]
    public async Task A_placement_projected_after_its_orders_erasure_does_not_bring_the_buyer_back()
    {
        OrderId order = new(Guid.CreateVersion7());
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.Orders (
                Id,
                CustomerId,
                Status,
                PlacedAt,
                Currency,
                ShipToLine1,
                ShipToLine2,
                ShipToCity,
                ShipToPostalCode,
                ShipToCountry
            )
            VALUES ({0}, {1}, 'Placed', SYSDATETIMEOFFSET(), 'EUR', '', NULL, '', '', 'ZZ')
            """,
            order.Value,
            Guid.Empty);

        await ProjectAsync(order, PlacedEvent(order));

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.OrderSummaries
            WHERE OrderId = {0}
                AND CustomerId IS NULL
                AND PlacedAt IS NOT NULL
            """,
            order.Value)).ShouldBe(1, "the row is projected, and the erased order's buyer stays off it");
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        string? tag = null;
        foreach (KeyValuePair<string, object?> pair in tags)
            tag = pair.Value as string;

        _recorded.Enqueue((instrument.Name, value, tag));
    }

    private (double Value, string? Tag)[] Recorded(string instrument) =>
        [.. _recorded.Where(r => r.Instrument == instrument).Select(r => (r.Value, r.Tag))];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_despatch_in_its_packings_own_instant_is_the_status_in_either_order(bool packedFirst)
    {
        // A despatch packs a Confirmed order in one unit of work and one clock read (ADR-314).
        OrderId order = new(Guid.CreateVersion7());
        DateTimeOffset at = Placed.AddHours(2);
        OrderPackedDomainEvent packed = new(
            order,
            Money.Of(19.99m, "EUR"),
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, Money.Of(19.99m, "EUR"))],
            [],
            at);
        OrderShippedDomainEvent shipped = new(order, Customer(order), TrackingNumber.Of("TRK-1"), at);

        await ProjectAsync(order, PlacedEvent(order));
        await ProjectAsync(order, ConfirmedEvent(order, Placed.AddMinutes(3)));
        await ProjectAsync(order, packedFirst ? packed : shipped);
        await ProjectAsync(order, packedFirst ? shipped : packed);

        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.Shipped));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_summary_holds_the_latest_revisions_total_in_any_arrival_order(bool amendedFirst)
    {
        // The lane is unordered (§9.4), so a stale revision and the placement itself may each arrive last (ADR-319).
        OrderId order = new(Guid.CreateVersion7());
        object[] events = amendedFirst
            ? [AmendedEvent(order, 2, 17.99m), AmendedEvent(order, 1, 18.99m), PlacedEvent(order)]
            : [PlacedEvent(order), AmendedEvent(order, 1, 18.99m), AmendedEvent(order, 2, 17.99m)];

        foreach (object domainEvent in events)
            await ProjectAsync(order, domainEvent);
        await ProjectAsync(order, AmendedEvent(order, 1, 18.99m));

        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = TotalAmount FROM ordering.OrderSummaries WHERE OrderId = {0}",
            order.Value)).ShouldBe(17.99m, "a placement or a revision already passed never writes its older total");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = Revision FROM ordering.OrderSummaries WHERE OrderId = {0}",
            order.Value)).ShouldBe(2);
    }

    [Theory]
    [InlineData("placed repriced", 24.99)]
    [InlineData("repriced placed", 24.99)]
    [InlineData("repriced again", 21.99)]
    [InlineData("again repriced", 21.99)]
    [InlineData("again placed", 21.99)]
    [InlineData("repriced amended", 17.99)]
    [InlineData("amended repriced", 17.99)]
    [InlineData("amended placed repriced", 17.99)]
    [InlineData("repriced amended placed", 17.99)]
    [InlineData("placed repriced repriced", 24.99)]
    public async Task The_summary_holds_the_new_prices_total_until_an_amendment_in_any_arrival_order(
        string arrivals,
        decimal total)
    {
        // An amendment follows the payment, so whatever was priced before it never replaces its total (ADR-420).
        OrderId order = new(Guid.CreateVersion7());

        foreach (string arrival in arrivals.Split(' '))
            await ProjectAsync(
                order,
                arrival switch
                {
                    "placed" => PlacedEvent(order),
                    "repriced" => RepricedEvent(order, 2, 24.99m),
                    "again" => RepricedEvent(order, 3, 21.99m),
                    _ => AmendedEvent(order, 1, 17.99m)
                });

        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = TotalAmount FROM ordering.OrderSummaries WHERE OrderId = {0}",
            order.Value)).ShouldBe(total);
    }

    [Fact]
    public async Task A_new_price_that_outruns_its_placement_leaves_the_order_waiting_for_its_payment()
    {
        OrderId order = new(Guid.CreateVersion7());

        await ProjectAsync(order, RepricedEvent(order, 2, 24.99m));
        await ProjectAsync(order, PlacedEvent(order));

        (await StatusAsync(order)).ShouldBe(nameof(OrderStatus.AwaitingPayment));
        Recorded("orders.placed").ShouldBe([(1d, "EUR")]);
    }

    private async Task ProjectAsync(OrderId order, params object[] events)
    {
        await fixture.StageOutboxAsync(
        [
            .. events.Select(e =>
                OutboxMessage.Stage(e, OutboxLane.Local, order.Value, fixture.MessageTypes, fixture.OutboxJson))
        ]);

        await fixture.ProcessOutboxBatchAsync();
    }

    private Task<string> StatusAsync(OrderId order) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM ordering.OrderSummaries WHERE OrderId = {0}",
            order.Value);

    private async Task<ProductId> ProductAsync(string? taxCategory)
    {
        ProductId product = ProductId.New();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductUnits (ProductId, Unit, QuantityStep, QuantityTolerance, TaxCategory)
            VALUES ({0}, 'pc', 1, 0, NULLIF({1}, ''))
            """,
            product.Value,
            taxCategory ?? string.Empty);
        return product;
    }

    private static OrderLineSnapshot TaxedLine(ProductId product, string category) =>
        new(
            OrderLineId.New(),
            product,
            1,
            Money.Of(10m, "EUR"),
            Tax: new LineTax(category, 0.2m, Money.Of(1.67m, "EUR")));

    private static CustomerId Customer(OrderId order) => new(order.Value);

    private static OrderPlacedDomainEvent PlacedEvent(OrderId order) =>
        new(
            order,
            Customer(order),
            Money.Of(19.99m, "EUR"),
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, Money.Of(19.99m, "EUR"))],
            [],
            Placed);

    private static OrderAmendedDomainEvent AmendedEvent(OrderId order, int revision, decimal total) =>
        new(
            order,
            revision,
            Money.Of(total, "EUR"),
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, Money.Of(total, "EUR"))],
            Placed.AddMinutes(10 + revision));

    private static OrderRepricedDomainEvent RepricedEvent(OrderId order, int attempt, decimal total)
    {
        Money amount = Money.Of(total, "EUR");
        return new(
            order,
            attempt,
            amount,
            amount,
            new OrderBreakdown(amount, Money.Of(0m, "EUR"), PricesIncludeTax: true),
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, amount)],
            Placed.AddMinutes(30 + attempt),
            Money.Of(19.99m, "EUR"),
            null,
            Placed.AddMinutes(attempt));
    }

    private static OrderCancelledDomainEvent CancelledEvent(OrderId order, DateTimeOffset at) =>
        new(order, Customer(order), CancellationReason.PaymentTimeout, CancellationOrigin.Workflow, [], at);

    private static OrderConfirmedDomainEvent ConfirmedEvent(OrderId order, DateTimeOffset at) =>
        new(
            order,
            Customer(order),
            PaymentReference.Of("pay-1"),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            Money.Of(19.99m, "EUR"),
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, Money.Of(19.99m, "EUR"))],
            [],
            at);
}
