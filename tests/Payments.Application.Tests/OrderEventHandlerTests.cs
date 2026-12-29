using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Payments.Application.Orders.EndErasedOrder;
using Payments.Application.Orders.RecordOrderAmended;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Orders.RecordOrderPlaced;
using Payments.Application.Privacy;
using Payments.Application.Refunds.AskSavedRefund;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

public class OrderEventHandlerTests
{
    private static readonly DateTimeOffset Occurred = new(2026, 9, 18, 9, 0, 0, TimeSpan.Zero);

    private sealed class RecordingDispatcher : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct)
        {
            Sent.Add(command);
            object answer = command switch
            {
                RecordOrderCancelledCommand => Result.Success<IReadOnlyList<int>>([]),
                RecordOrderAmendedCommand => Result.Success<AmendedReturn?>(null),
                AskSavedRefundCommand => Result.Success<AskedRefund?>(null),
                _ => Result.Success()
            };
            return Task.FromResult((TResult)answer);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task OrderPlaced_records_the_payer_the_total_and_the_currency_at_the_events_instant()
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();

        await new OrderPlacedHandler(dispatcher, new Erased(false)).HandleAsync(
            new OrderPlaced
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = Occurred,
                OrderId = order,
                CustomerId = customer,
                TotalAmount = 42.10m,
                AuthorisationAmount = 42.10m,
                Currency = "EUR",
                Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 42.10m)],
                ErasedUnder = []
            },
            TestContext.Current.CancellationToken);

        dispatcher.Sent
            .ShouldHaveSingleItem()
            .ShouldBe(new RecordOrderPlacedCommand(order, customer, 42.10m, 42.10m, "EUR", Occurred, []));
    }

    [Fact]
    public async Task OrderPlaced_records_the_total_and_the_larger_authorisation_amount_beside_it()
    {
        RecordingDispatcher dispatcher = new();
        Erased erased = new(true);
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();

        await new OrderPlacedHandler(dispatcher, erased).HandleAsync(
            PlacedWithTolerance(order, customer, [request]) with { PaymentChannel = "cash" },
            TestContext.Current.CancellationToken);

        RecordOrderPlacedCommand recorded = dispatcher.Sent[0].ShouldBeOfType<RecordOrderPlacedCommand>();
        recorded.OrderId.ShouldBe(order);
        recorded.CustomerId.ShouldBe(customer);
        recorded.TotalAmount.ShouldBe(42.10m, "the despatch captures the total");
        recorded.AuthorisationAmount.ShouldBe(46.31m, "the saga asks for the bound (ADR-315)");
        recorded.Currency.ShouldBe("EUR");
        recorded.PlacedAt.ShouldBe(Occurred);
        recorded.Channel.ShouldBe("cash");
        recorded.ErasedUnder.ShouldBe([request]);
        erased.PlacedAfter.ShouldHaveSingleItem().ShouldBe([request]);
        dispatcher.Sent[1].ShouldBe(new EndErasedOrderCommand(order, customer));
    }

    [Fact]
    public async Task The_check_is_bounded_by_the_instant_the_order_was_placed()
    {
        Erased erased = new(false);

        await new OrderPlacedHandler(new RecordingDispatcher(), erased)
            .HandleAsync(Placed(Guid.CreateVersion7(), []), TestContext.Current.CancellationToken);

        erased.SourcedAt.ShouldHaveSingleItem().ShouldBe(Occurred, "the data was taken then (ADR-139)");
    }

    [Fact]
    public async Task The_requests_the_order_was_placed_after_are_stored_and_handed_to_the_check()
    {
        RecordingDispatcher dispatcher = new();
        Erased erased = new(false);
        Guid request = Guid.CreateVersion7();

        await new OrderPlacedHandler(dispatcher, erased)
            .HandleAsync(Placed(Guid.CreateVersion7(), [request]), TestContext.Current.CancellationToken);

        dispatcher.Sent.OfType<RecordOrderPlacedCommand>().ShouldHaveSingleItem().ErasedUnder.ShouldBe([request]);
        erased.PlacedAfter.ShouldHaveSingleItem().ShouldBe([request]);
    }

    [Fact]
    public async Task A_customer_the_audit_rows_name_has_the_one_order_ended_after_it_is_recorded()
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        Erased erased = new(true)
        {
            OnAsked = () => dispatcher.Sent.ShouldHaveSingleItem().ShouldBeOfType<RecordOrderPlacedCommand>()
        };

        await new OrderPlacedHandler(dispatcher, erased)
            .HandleAsync(Placed(order, [], customer), TestContext.Current.CancellationToken);

        dispatcher.Sent.Count.ShouldBe(2, "the record has to commit before the check");
        dispatcher.Sent[1].ShouldBe(new EndErasedOrderCommand(order, customer));
        erased.Asked.ShouldBe([customer]);
    }

    [Fact]
    public async Task A_customer_nobody_erased_is_recorded_and_nothing_more()
    {
        RecordingDispatcher dispatcher = new();

        await new OrderPlacedHandler(dispatcher, new Erased(false))
            .HandleAsync(Placed(Guid.CreateVersion7(), []), TestContext.Current.CancellationToken);

        dispatcher.Sent.ShouldHaveSingleItem().ShouldBeOfType<RecordOrderPlacedCommand>();
    }

    private static OrderPlaced Placed(Guid order, IReadOnlyList<Guid> erasedUnder, Guid? customer = null) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = Occurred,
        OrderId = order,
        CustomerId = customer ?? Guid.CreateVersion7(),
        TotalAmount = 42.10m,
        AuthorisationAmount = 42.10m,
        Currency = "EUR",
        Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 42.10m)],
        ErasedUnder = erasedUnder
    };

    private static OrderPlaced PlacedWithTolerance(Guid order, Guid customer, IReadOnlyList<Guid> erasedUnder) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order,
        OccurredAt = Occurred,
        OrderId = order,
        CustomerId = customer,
        TotalAmount = 42.10m,
        AuthorisationAmount = 46.31m,
        Currency = "EUR",
        Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "KGM", 1.25m, 33.68m)],
        ErasedUnder = erasedUnder
    };

    private sealed class Erased(bool erased) : IErasedSubjects
    {
        public List<Guid> Asked { get; } = [];

        public List<IReadOnlyCollection<Guid>> PlacedAfter { get; } = [];

        public List<DateTimeOffset> SourcedAt { get; } = [];

        public Action? OnAsked { get; set; }

        public Task<bool> IsErasedAsync(
            Guid subjectId,
            IReadOnlyCollection<Guid> placedAfter,
            DateTimeOffset sourcedAt,
            CancellationToken ct)
        {
            Asked.Add(subjectId);
            PlacedAfter.Add(placedAfter);
            SourcedAt.Add(sourcedAt);
            OnAsked?.Invoke();

            return Task.FromResult(erased);
        }
    }

    [Fact]
    public async Task OrderCancelled_records_the_cancellation_at_the_events_instant()
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();

        await new OrderCancelledHandler(dispatcher).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = Occurred,
                OrderId = order,
                CustomerId = Guid.CreateVersion7(),
                Reason = CancelReasons.CustomerRequest
            },
            TestContext.Current.CancellationToken);

        dispatcher.Sent.Count.ShouldBe(2);
        dispatcher.Sent[0].ShouldBe(new RecordOrderCancelledCommand(order, Occurred));
        dispatcher.Sent[1].ShouldBeOfType<AskSavedRefundCommand>().OrderId.ShouldBe(order);
    }

    [Fact]
    public async Task OrderAmended_records_the_revision_the_total_and_the_currency()
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();

        await new OrderAmendedHandler(dispatcher).HandleAsync(
            new OrderAmended
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = Occurred,
                OrderId = order,
                Revision = 2,
                TotalAmount = 39.50m,
                Currency = "EUR",
                Lines = [new AmendedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "kg", 1.2m, 1.1m, 35.90m)]
            },
            TestContext.Current.CancellationToken);

        dispatcher.Sent.Count.ShouldBe(2);
        dispatcher.Sent[0].ShouldBe(new RecordOrderAmendedCommand(order, 2, 39.50m, "EUR"));
        dispatcher.Sent[1].ShouldBeOfType<AskSavedRefundCommand>().OrderId.ShouldBe(order);
    }
}
