using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.ReturnMovedLines;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-381's two commands: a line moved to another location, and one put back.</summary>
public class OrderLineMoveHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private readonly Order _order = Confirmed();

    [Fact]
    public async Task A_move_is_applied_at_once_though_the_customer_takes_nothing_else()
    {
        var far = Guid.CreateVersion7();

        Result result = await Amend(far);

        result.IsSuccess.ShouldBeTrue();
        _order.Proposals.ShouldBeEmpty();
        _order.Lines[0].Location.ShouldBe(new LocationId(far));
    }

    [Fact]
    public async Task A_refused_move_puts_the_line_back_and_its_repeat_changes_nothing()
    {
        var far = Guid.CreateVersion7();
        var near = Guid.CreateVersion7();
        await Amend(far);

        (await Return(far, near)).IsSuccess.ShouldBeTrue();
        (await Return(far, near)).IsSuccess.ShouldBeTrue();

        _order.Lines[0].Location.ShouldBe(new LocationId(near));
        _order.Revision.ShouldBe(2);
    }

    [Fact]
    public async Task A_packed_order_and_one_this_service_lacks_are_left_alone()
    {
        var far = Guid.CreateVersion7();
        await Amend(far);
        _order.MarkPacked(Now);

        (await Return(far, Guid.CreateVersion7())).Error.ShouldBe(OrderErrors.NotAmendable);
        (await Handler().HandleAsync(
                new ReturnMovedLinesCommand(Guid.CreateVersion7(), 1, []),
                TestContext.Current.CancellationToken))
            .Error.ShouldBe(OrderErrors.NotFound);

        _order.Lines[0].Location.ShouldBe(new LocationId(far));
    }

    [Fact]
    public void An_empty_location_is_refused_on_its_field()
    {
        AmendOrderCommand command = new(
            _order.Id.Value,
            Guid.CreateVersion7(),
            [new AmendedQuantity(_order.Lines[0].Id.Value, 2m, Guid.Empty)],
            CommandOrigin.User);

        new AmendOrderValidator().Validate(command).Errors.ShouldHaveSingleItem()
            .PropertyName.ShouldBe("Lines[0].LocationId");
    }

    [Fact]
    public async Task Inventorys_answer_becomes_the_command_with_each_place_where_it_belongs()
    {
        var dispatcher = new Recorder();
        UnmovedLine line = new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        await new StockMoveFailedHandler(dispatcher).HandleAsync(
            new StockMoveFailed
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order.Id.Value,
                OccurredAt = Now,
                OrderId = _order.Id.Value,
                Revision = 4,
                Lines = [line]
            },
            TestContext.Current.CancellationToken);

        ReturnMovedLinesCommand sent = dispatcher.Sent.ShouldBeOfType<ReturnMovedLinesCommand>();
        (sent.OrderId, sent.Revision).ShouldBe((_order.Id.Value, 4));
        sent.Lines.ShouldBe([new ReturnedLine(line.ProductId, line.RequestedLocationId, line.LocationId)]);
    }

    private Task<Result> Amend(Guid to) =>
        new AmendOrderHandler(
                new OneOrder(_order),
                new NoPrices(),
                TestUser.Nobody,
                TimeProvider.System,
                new OrderFulfilmentOptions(),
                new OrderAmendmentOptions(),
                new TaxOptions())
            .HandleAsync(
                new AmendOrderCommand(
                    _order.Id.Value,
                    Guid.CreateVersion7(),
                    [new AmendedQuantity(_order.Lines[0].Id.Value, 2m, to)],
                    CommandOrigin.System),
                TestContext.Current.CancellationToken);

    private Task<Result> Return(Guid asked, Guid heldAt) =>
        Handler().HandleAsync(
            new ReturnMovedLinesCommand(
                _order.Id.Value,
                _order.Revision,
                [new ReturnedLine(_order.Lines[0].ProductId.Value, asked, heldAt)]),
            TestContext.Current.CancellationToken);

    private ReturnMovedLinesHandler Handler() => new(new OneOrder(_order), TimeProvider.System);

    private static Order Confirmed()
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 2m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Now,
            SubstitutionPolicy.Refuse);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        return order;
    }

    private sealed class OneOrder(Order order) : IOrderRepository
    {
        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
            Task.FromResult(id == order.Id ? order : null);

        public void Add(Order added) => throw new NotSupportedException();
    }

    private sealed class NoPrices : IProductPriceReader
    {
        public Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
            IReadOnlyCollection<ProductId> productIds,
            string currency,
            CancellationToken ct) =>
            throw new NotSupportedException("A move prices nothing.");
    }

    private sealed class Recorder : IDispatcher
    {
        public object? Sent { get; private set; }

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct)
        {
            Sent = command;
            return Task.FromResult((TResult)(object)Result.Success());
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
