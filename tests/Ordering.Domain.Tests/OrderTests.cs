using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>§5.4's aggregate, whose rules live in <see cref="Order"/> and nowhere else.</summary>
public class OrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    private static Address AnAddress() =>
        Address.Of("1 Test Street", null, "Almaty", "050000", "KZ");

    private static OrderItem AnItem(
        decimal price = 10m,
        decimal quantity = 1) =>
        new(ProductId.New(), UnitsOfMeasure.Piece, quantity, Money.Of(price, "EUR"), 0m);

    // Each line a piece, but for the tests whose subject is the unit and which call Order.Place themselves.
    private static Order AnOrder(params (ProductId Product, decimal Quantity, Money UnitPrice)[] items) =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            AnAddress(),
            items.Length == 0
                ? [AnItem()]
                : items.Select(i => new OrderItem(i.Product, UnitsOfMeasure.Piece, i.Quantity, i.UnitPrice, 0m)),
            "EUR",
            [],
            Now);

    [Fact]
    public void Place_starts_the_order_awaiting_stock_and_raises_one_event()
    {
        var customer = new CustomerId(Guid.CreateVersion7());

        Order order = Order.Place(customer, AnAddress(), [AnItem(10m, 2)], "EUR", [], Now);

        order.Status.ShouldBe(OrderStatus.AwaitingStock, "Draft is the constructor's state, not Place's");
        order.CustomerId.ShouldBe(customer);
        order.PlacedAt.ShouldBe(Now);
        order.Total.ShouldBe(Money.Of(20m, "EUR"));

        OrderPlacedDomainEvent placed = order.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<OrderPlacedDomainEvent>();
        placed.OrderId.ShouldBe(order.Id);
        placed.CustomerId.ShouldBe(customer);
        placed.OccurredAt.ShouldBe(Now);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("cash")]
    public void Place_says_the_payment_channel_that_was_asked_for(string? channel)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            AnAddress(),
            [AnItem()],
            "EUR",
            [],
            Now,
            paymentChannel: channel);

        order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single().PaymentChannel.ShouldBe(channel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Place_holds_the_prices_to_no_time_where_no_hold_is_on(bool stated)
    {
        Order order = PlacedUnder(stated ? PriceHoldRules.Off : null, AnItem());

        order.PriceHeldUntil.ShouldBeNull();
        order.PriceWindow.ShouldBeNull();
        order.PriceLimit.ShouldBeNull();
        order.PaymentAttempt.ShouldBe(1);
        OrderPlacedDomainEvent placed = order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single();
        placed.PriceHeldUntil.ShouldBeNull();
        placed.PriceLimit.ShouldBeNull();
    }

    [Fact]
    public void Place_holds_the_prices_by_the_unit_price_and_the_total_and_says_until_when()
    {
        PriceHoldRules hold = PriceHoldRules.Off with
        {
            Enabled = true,
            DefaultWindow = TimeSpan.FromMinutes(30),
            Rules =
            [
                new PriceHoldRule("EUR", PriceMeasure.UnitPrice, 20m, null, TimeSpan.FromMinutes(12)),
                new PriceHoldRule("EUR", PriceMeasure.OrderTotal, 100m, null, TimeSpan.FromMinutes(20))
            ],
            OverallLimit = TimeSpan.FromMinutes(70)
        };

        // Ten a piece, so only the total of ten of them is above a rule's lowest.
        Order order = PlacedUnder(hold, AnItem(10m, 10));

        order.PriceWindow.ShouldBe(TimeSpan.FromMinutes(20));
        order.PriceHeldUntil.ShouldBe(Now.AddMinutes(20));
        order.PriceLimit.ShouldBe(Now.AddMinutes(70));
        order.PaymentAttempt.ShouldBe(1);
        OrderPlacedDomainEvent placed = order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single();
        placed.PriceHeldUntil.ShouldBe(order.PriceHeldUntil);
        placed.PriceLimit.ShouldBe(order.PriceLimit);
        PlacedUnder(hold, AnItem(10m), AnItem(25m)).PriceWindow.ShouldBe(TimeSpan.FromMinutes(12));
    }

    private static Order PlacedUnder(PriceHoldRules? hold, params OrderItem[] items) =>
        Order.Place(new CustomerId(Guid.CreateVersion7()), AnAddress(), items, "EUR", [], Now, hold: hold);

    [Fact]
    public void Place_refuses_an_order_with_no_lines()
    {
        Should.Throw<DomainException>(() =>
            Order.Place(new CustomerId(Guid.CreateVersion7()), AnAddress(), [], "EUR", [], Now));
    }

    [Fact]
    public void Place_merges_two_lines_for_the_same_product()
    {
        var product = ProductId.New();
        Money price = Money.Of(5m, "EUR");

        Order order = AnOrder((product, 2, price), (product, 3, price));

        order.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(5);
        order.Total.ShouldBe(Money.Of(25m, "EUR"));
    }

    [Fact]
    public void Place_refuses_the_same_product_at_two_different_prices()
    {
        // The merge keeps the price it already holds, so without this guard the €7 line would be absorbed at €5.
        var product = ProductId.New();

        Should.Throw<DomainException>(() =>
            AnOrder((product, 2, Money.Of(5m, "EUR")), (product, 3, Money.Of(7m, "EUR"))));
    }

    [Fact]
    public void Place_refuses_a_line_in_another_currency()
    {
        Should.Throw<DomainException>(() =>
            Order.Place(
                new CustomerId(Guid.CreateVersion7()),
                AnAddress(),
                [new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(1m, "USD"), 0m)],
                "EUR",
                [],
                Now));
    }

    [Fact]
    public void Place_keeps_the_requests_its_customer_was_erased_under_and_every_later_event_carries_them()
    {
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();

        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            AnAddress(),
            [AnItem()],
            "EUR",
            [first, second, first],
            Now);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);

        order.ErasedUnder.ShouldBe([first, second]);
        order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single().ErasedUnder.ShouldBe([first, second]);
        order.DomainEvents.OfType<OrderConfirmedDomainEvent>().Single().ErasedUnder.ShouldBe([first, second]);
    }

    [Fact]
    public void Cancel_carries_the_requests_the_order_was_placed_under()
    {
        Guid request = Guid.CreateVersion7();
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            AnAddress(),
            [AnItem()],
            "EUR",
            [request],
            Now);

        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        order.DomainEvents.OfType<OrderCancelledDomainEvent>().Single().ErasedUnder.ShouldBe([request]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Place_refuses_a_non_positive_quantity(int quantity)
    {
        Should.Throw<DomainException>(() => AnOrder((ProductId.New(), quantity, Money.Of(1m, "EUR"))));
    }

    [Fact]
    public void Place_keeps_a_fraction_to_the_thousandth_and_refuses_a_finer_one()
    {
        Order order = Measured((ProductId.New(), "KGM", 1.255m, Money.Of(19.99m, "EUR")));

        OrderLine line = order.Lines.ShouldHaveSingleItem();
        line.Quantity.ShouldBe(1.255m);
        line.Unit.ShouldBe("KGM");
        order.Total.Amount.ShouldBe(25.09m);

        // A fourth place would be rounded by the column without a word (ADR-282).
        Should.Throw<DomainException>(() => Measured((ProductId.New(), "KGM", 1.2555m, Money.Of(1m, "EUR"))))
            .Message.ShouldBe("A quantity has no more decimal places than its unit allows.");
    }

    [Fact]
    public void Place_refuses_a_fraction_of_a_piece()
    {
        // The unit's places, not the column's: half a chair is a quantity no unit row could step to (ADR-311).
        Should.Throw<DomainException>(() => AnOrder((ProductId.New(), 1.5m, Money.Of(1m, "EUR"))))
            .Message.ShouldBe("A quantity has no more decimal places than its unit allows.");
    }

    [Fact]
    public void Place_refuses_a_unit_the_platform_does_not_list()
    {
        Should.Throw<DomainException>(() => Measured((ProductId.New(), "XYZ", 1m, Money.Of(1m, "EUR"))))
            .Message.ShouldBe("A line's unit must be one the platform lists.");
    }

    [Fact]
    public void Place_refuses_one_product_in_two_units()
    {
        ProductId product = ProductId.New();
        Money price = Money.Of(1m, "EUR");

        Should.Throw<DomainException>(() => Measured((product, "KGM", 1m, price), (product, "C62", 1m, price)))
            .Message.ShouldBe("A product cannot appear twice in different units.");
    }

    [Fact]
    public void Every_event_carries_each_lines_unit()
    {
        Order order = Measured((ProductId.New(), "KGM", 0.5m, Money.Of(10m, "EUR")));
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);

        order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single().Lines.Single().Unit.ShouldBe("KGM");
        order.DomainEvents.OfType<OrderConfirmedDomainEvent>().Single().Lines.Single().Unit.ShouldBe("KGM");
    }

    private static Order Measured(params (ProductId Product, string Unit, decimal Quantity, Money UnitPrice)[] items) =>
        Toleranced(0m, items);

    private static Order Toleranced(
        decimal tolerance,
        params (ProductId Product, string Unit, decimal Quantity, Money UnitPrice)[] items) =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            AnAddress(),
            items.Select(i => new OrderItem(i.Product, i.Unit, i.Quantity, i.UnitPrice, tolerance)),
            "EUR",
            [],
            Now);

    [Fact]
    public void Place_holds_each_line_at_its_upper_bound_and_the_event_carries_the_sum()
    {
        Order order = Toleranced(
            0.1m,
            (ProductId.New(), "KGM", 1.25m, Money.Of(10m, "EUR")),
            (ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2m, "EUR")));

        order.Lines.Select(l => l.UpperBound).ShouldBe([1.375m, 3m], "a piece's bound is cut to whole pieces");
        order.Total.ShouldBe(Money.Of(18.50m, "EUR"));
        order.AuthorisationAmount.ShouldBe(Money.Of(19.75m, "EUR"));
        order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single().AuthorisationAmount
            .ShouldBe(Money.Of(19.75m, "EUR"));
    }

    [Fact]
    public void A_merged_line_is_bounded_on_its_merged_quantity()
    {
        ProductId product = ProductId.New();

        Order order = Toleranced(
            0.1m,
            (product, "KGM", 0.005m, Money.Of(100m, "EUR")),
            (product, "KGM", 0.005m, Money.Of(100m, "EUR")));

        order.Lines.Single().UpperBound.ShouldBe(0.011m, "two bounds cut apart would be 0.010");
    }

    [Fact]
    public void Place_refuses_a_product_given_twice_with_different_tolerances()
    {
        ProductId product = ProductId.New();

        Should.Throw<DomainException>(() =>
            Order.Place(
                new CustomerId(Guid.CreateVersion7()),
                AnAddress(),
                [
                    new(product, "KGM", 1m, Money.Of(10m, "EUR"), 0.1m),
                    new(product, "KGM", 1m, Money.Of(10m, "EUR"), 0.2m)
                ],
                "EUR",
                [],
                Now));
    }

    [Fact]
    public void With_no_tolerance_the_amount_to_authorise_is_the_total()
    {
        Order order = AnOrder((ProductId.New(), 3, Money.Of(2.50m, "EUR")));

        order.AuthorisationAmount.ShouldBe(order.Total);
    }

    [Fact]
    public void The_amount_held_is_what_the_confirmation_carried_or_the_bound_and_nothing_before_it()
    {
        Order carried = Toleranced(0.1m, (ProductId.New(), "KGM", 1m, Money.Of(10m, "EUR")));
        Order older = Toleranced(0.1m, (ProductId.New(), "KGM", 1m, Money.Of(10m, "EUR")));
        carried.ConfirmStock(Now);
        older.ConfirmStock(Now);

        carried.HeldAmount.ShouldBeNull("no payment was authorised yet");

        carried.ConfirmPayment(PaymentReference.Of("pay-1"), Now, 10m);
        older.ConfirmPayment(PaymentReference.Of("pay-2"), Now);

        carried.HeldAmount.ShouldBe(Money.Of(10m, "EUR"), "a channel that does not hold took the total");
        older.HeldAmount.ShouldBe(Money.Of(11m, "EUR"), "a saga older than the member asked for the bound");
    }

    [Fact]
    public void The_lines_collection_is_a_read_only_view()
    {
        // §5.4's "callers cannot bypass AddLine": the property type carries no mutator.
        Order order = AnOrder();

        order.Lines.ShouldBeAssignableTo<IReadOnlyList<OrderLine>>();
        (order.Lines as ICollection<OrderLine>)?.IsReadOnly.ShouldBe(true);
    }

    [Fact]
    public void The_placed_event_snapshots_the_lines_rather_than_aliasing_them()
    {
        // §5.5's "snapshot, never alias": a line added later must not appear inside the earlier event.
        var product = ProductId.New();
        Money price = Money.Of(5m, "EUR");
        Order order = AnOrder((product, 1, price), (product, 1, price));

        OrderPlacedDomainEvent placed = order.DomainEvents.OfType<OrderPlacedDomainEvent>().Single();

        placed.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(
            2,
            "both items merged into one line before the event was raised");
    }

    [Fact]
    public void The_happy_path_walks_the_status_machine_to_shipped()
    {
        Order order = AnOrder();

        order.ConfirmStock(Now);
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);

        order.ConfirmPayment(PaymentReference.Of("pay_123"), Now);
        order.Status.ShouldBe(OrderStatus.Confirmed);

        order.MarkPacked(Now);
        order.Status.ShouldBe(OrderStatus.Packed);

        order.MarkShipped(TrackingNumber.Of("TRK-1"), Now);
        order.Status.ShouldBe(OrderStatus.Shipped);

        order.DomainEvents.Select(e => e.GetType()).ShouldBe(
            [
                typeof(OrderPlacedDomainEvent),
                typeof(OrderStockConfirmedDomainEvent),
                typeof(OrderConfirmedDomainEvent),
                typeof(OrderPackedDomainEvent),
                typeof(OrderShippedDomainEvent)
            ],
            "one event per transition, in the order they happened");
    }

    [Fact]
    public void A_transition_out_of_the_wrong_status_is_refused()
    {
        Order order = AnOrder();

        // AwaitingStock, so payment has nothing to confirm yet.
        Should.Throw<DomainException>(() => order.ConfirmPayment(PaymentReference.Of("pay_1"), Now));
        Should.Throw<DomainException>(() => order.MarkShipped(TrackingNumber.Of("TRK-1"), Now));
        Should.Throw<DomainException>(() => order.MarkPacked(Now));
    }

    [Fact]
    public void A_confirmed_order_is_not_shipped_before_it_is_packed()
    {
        Order order = AnOrder();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay_1"), Now);

        Should.Throw<DomainException>(() => order.MarkShipped(TrackingNumber.Of("TRK-1"), Now));
        order.Status.ShouldBe(OrderStatus.Confirmed);
    }

    [Fact]
    public void Packing_carries_the_final_lines_and_total_and_its_repetition_changes_nothing()
    {
        Order order = AnOrder((ProductId.New(), 2, Money.Of(10m, "EUR")), (ProductId.New(), 1, Money.Of(5m, "EUR")));
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay_1"), Now);

        order.MarkPacked(Now);
        order.MarkPacked(Now.AddMinutes(1));
        order.MarkShipped(TrackingNumber.Of("TRK-1"), Now.AddMinutes(2));
        order.MarkPacked(Now.AddMinutes(3));

        order.Status.ShouldBe(OrderStatus.Shipped);
        OrderPackedDomainEvent packed = order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem();
        packed.Total.ShouldBe(Money.Of(25m, "EUR"));
        packed.Lines.Select(l => l.Quantity).ShouldBe([2m, 1m]);
        packed.CustomerId.ShouldBe(order.CustomerId);
        packed.ErasedUnder.ShouldBe(order.ErasedUnder);
        packed.OccurredAt.ShouldBe(Now);
    }

    [Fact]
    public void A_cancelled_order_is_not_packed()
    {
        Order order = AnOrder();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay_1"), Now);
        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        Should.Throw<DomainException>(() => order.MarkPacked(Now));
    }

    [Fact]
    public void A_packed_order_can_still_be_cancelled()
    {
        Order order = AnOrder();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay_1"), Now);
        order.MarkPacked(Now);

        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        order.Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public void Cancel_moves_to_cancelled_and_raises_the_event_with_its_reason()
    {
        Order order = AnOrder();

        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        order.Status.ShouldBe(OrderStatus.Cancelled);
        OrderCancelledDomainEvent cancelled = order.DomainEvents
            .OfType<OrderCancelledDomainEvent>()
            .ShouldHaveSingleItem();
        cancelled.Reason.ShouldBe(CancellationReason.CustomerRequest);
        cancelled.Origin.ShouldBe(CancellationOrigin.User);
        cancelled.CustomerId.ShouldBe(order.CustomerId);
    }

    [Theory]
    [InlineData(CancellationReason.CustomerRequest, CancellationOrigin.Workflow)]
    [InlineData(CancellationReason.PaymentDeclined, CancellationOrigin.User)]
    public void The_origin_is_carried_independently_of_the_reason(
        CancellationReason reason,
        CancellationOrigin origin)
    {
        // Pairings a derived origin would get wrong, both reachable because §11.4's endpoint parses every reason.
        Order order = AnOrder();

        order.Cancel(reason, origin, Now);

        OrderCancelledDomainEvent cancelled = order.DomainEvents
            .OfType<OrderCancelledDomainEvent>()
            .ShouldHaveSingleItem();
        cancelled.Reason.ShouldBe(reason);
        cancelled.Origin.ShouldBe(origin);
    }

    [Fact]
    public void Cancel_is_idempotent_and_raises_nothing_the_second_time()
    {
        // §5.4: events arrive at-least-once, so a repeated cancellation is not
        // an error — and must not stage a second outbox row either.
        Order order = AnOrder();

        order.Cancel(CancellationReason.OutOfStock, CancellationOrigin.Workflow, Now);
        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now.AddMinutes(1));

        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.DomainEvents
            .OfType<OrderCancelledDomainEvent>()
            .ShouldHaveSingleItem()
            .Reason.ShouldBe(CancellationReason.OutOfStock, "the first cancellation is the one that happened");
    }

    [Fact]
    public void A_shipped_order_cannot_be_cancelled()
    {
        Order order = AnOrder();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay_1"), Now);
        order.MarkPacked(Now);
        order.MarkShipped(TrackingNumber.Of("TRK-1"), Now);

        Should.Throw<DomainException>(
            () => order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now));
    }

    [Fact]
    public void Clearing_the_events_leaves_the_state_alone()
    {
        Order order = AnOrder();

        order.ClearDomainEvents();

        order.DomainEvents.ShouldBeEmpty();
        order.Status.ShouldBe(OrderStatus.AwaitingStock);
    }
}
