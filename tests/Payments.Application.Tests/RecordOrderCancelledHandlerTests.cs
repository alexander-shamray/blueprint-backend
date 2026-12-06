using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Orders;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

public class RecordOrderCancelledHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeOrderStore _orders = new();
    private readonly FakeIntents _intents;
    private readonly FakeRefunds _refunds = new();
    private readonly FakeProvider _provider = new();
    private readonly OneChannel _channels;

    public RecordOrderCancelledHandlerTests()
    {
        _intents = new FakeIntents(_orders);
        _channels = new OneChannel(_provider);
    }

    private RecordOrderCancelledHandler Handler() =>
        new(
            _orders,
            _intents,
            _refunds,
            _channels,
            new FixedClock(Now),
            NullLogger<RecordOrderCancelledHandler>.Instance);

    private PaymentIntent Captured(OrderId order, decimal taken = 42.10m)
    {
        PaymentIntent intent = PaymentIntent.Authorised(order, 42.10m, "EUR", "default", "psp_1", Now.AddHours(-1));
        intent.Capture(taken, Now.AddMinutes(-10)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    [Fact]
    public async Task A_captured_intent_is_refunded_for_what_was_taken_under_its_own_refund_id()
    {
        OrderId order = OrderId.New();
        Captured(order, taken: 40m);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Voids.ShouldBeEmpty("a void does not return money that was taken");
        _provider.Refunds.ShouldHaveSingleItem().ShouldBe(
            new RefundRequest(
                RefundRequest.CancellationRefundId(order.Value),
                "psp_1",
                40m,
                "EUR",
                DeclineReasons.OrderCancelled));

        Refund refund = _refunds.Added.ShouldHaveSingleItem();
        refund.Amount.ShouldBe(40m);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(order, "psp_1", 40m, "EUR", Now));
    }

    [Fact]
    public async Task A_captured_intent_already_refunded_is_not_refunded_twice()
    {
        OrderId order = OrderId.New();
        Captured(order);
        _refunds.Existing.Add(order);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refund_the_provider_only_accepts_or_declines_records_and_publishes_nothing(bool declined)
    {
        // ADR-257: nothing here settles it yet, so nothing says the money went back.
        OrderId order = OrderId.New();
        PaymentIntent intent = Captured(order);
        _provider.RefundAnswer = declined
            ? new RefundResult.Declined("refund_window_closed")
            : new RefundResult.Accepted();

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldHaveSingleItem();
        _provider.Refunds.ShouldHaveSingleItem();
        _refunds.Added.ShouldBeEmpty();
        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_provider_that_cannot_refund_throws_and_records_no_refund()
    {
        OrderId order = OrderId.New();
        Captured(order);
        _provider.RefundFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Handler().HandleAsync(
                new RecordOrderCancelledCommand(order.Value, Now),
                TestContext.Current.CancellationToken));
        _refunds.Added.ShouldBeEmpty("the unit rolls back and §9.8 retries it whole");
    }

    [Fact]
    public async Task An_authorised_intent_is_voided_under_the_void_key_and_refunded()
    {
        OrderId order = OrderId.New();
        _intents.Seed(PaymentIntent.Authorised(order, 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-1)));

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldBe([(order, Now)]);
        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(order.Value, "psp_1"));

        Refund refund = _refunds.Added.ShouldHaveSingleItem();
        refund.Reference.ShouldBe("psp_1");
        refund.Amount.ShouldBe(42.10m);
        refund.Currency.ShouldBe("EUR");
    }

    [Fact]
    public async Task An_intent_already_refunded_is_not_voided_twice()
    {
        OrderId order = OrderId.New();
        _intents.Seed(PaymentIntent.Authorised(order, 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-1)));
        _refunds.Existing.Add(order);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldHaveSingleItem();
        _provider.Voids.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_declined_intent_is_stamped_and_nothing_is_voided()
    {
        OrderId order = OrderId.New();
        _intents.Seed(PaymentIntent.Declined(order, 42.10m, "EUR", "default", "card_declined", Now));

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldHaveSingleItem();
        _provider.Voids.ShouldBeEmpty("ADR-047: no money was taken, so nothing moved back");
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task No_intent_is_stamped_and_nothing_is_voided()
    {
        OrderId order = OrderId.New();

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldHaveSingleItem("the stamp creates the tombstone record when none exists");
        _provider.Voids.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_stamp_is_taken_before_the_intent_is_read()
    {
        OrderId order = OrderId.New();

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _intents.GetCallsBeforeStamp.ShouldBe(0, "the stamp's lock is what serialises this against AuthorisePayment");
    }

    [Fact]
    public async Task A_provider_that_cannot_void_throws_and_records_no_refund()
    {
        OrderId order = OrderId.New();
        _intents.Seed(PaymentIntent.Authorised(order, 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-1)));
        _provider.VoidFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Handler().HandleAsync(
                new RecordOrderCancelledCommand(order.Value, Now),
                TestContext.Current.CancellationToken));
        _refunds.Added.ShouldBeEmpty("the unit rolls back and §9.8 retries it whole");
    }

    private PaymentIntent AwaitingCustomer(OrderId order)
    {
        PaymentIntent intent = PaymentIntent.Open(order, 42.10m, "EUR", "default", Now.AddMinutes(-1));
        intent.RequireAction(
            "psp_1",
            new PaymentAction(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15)),
            Now.AddMinutes(-1));
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    [Fact]
    public async Task A_pending_intent_with_an_action_is_cancelled_at_the_provider_and_declined()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = AwaitingCustomer(order);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(order.Value, "psp_1"));
        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.Action.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(
                new PaymentDeclinedDomainEvent(order, DeclineReasons.OrderCancelled, Now),
                "the verdict the saga's compensation waits on (ADR-235)");
        _refunds.Added.ShouldBeEmpty("nothing was held, so nothing is recorded as moved back");
    }

    [Fact]
    public async Task A_pending_intent_not_yet_started_is_cancelled_and_declined_with_no_provider_call()
    {
        // The provider is being asked at this moment, with no lock held; its answer finds the intent cancelled.
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Open(order, 42.10m, "EUR", "default", Now.AddMinutes(-1));
        _intents.Seed(intent);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Voids.ShouldBeEmpty("there is no reference to cancel yet");
        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentDeclinedDomainEvent>();
    }

    [Fact]
    public async Task Money_taken_and_not_returned_is_not_declined_by_the_cancellation()
    {
        // ADR-246: a decline would tell the customer nothing was charged while the money is still taken.
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Open(order, 42.10m, "EUR", "default", Now.AddMinutes(-1));
        intent.HoldUnreturned("psp_1");
        _intents.Seed(intent);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        intent.Status.ShouldBe(PaymentIntentStatus.Unreturned);
        intent.DomainEvents.ShouldBeEmpty();
        _provider.Voids.ShouldBeEmpty("a void does not return money that was taken");
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancellation_delivered_twice_declines_once()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = AwaitingCustomer(order);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);
        intent.ClearDomainEvents();

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now.AddSeconds(1)),
            TestContext.Current.CancellationToken);

        _provider.Voids.Count.ShouldBe(1);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_void_that_fails_leaves_the_intent_pending()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = AwaitingCustomer(order);
        _provider.VoidFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Handler().HandleAsync(
                new RecordOrderCancelledCommand(order.Value, Now),
                TestContext.Current.CancellationToken));

        intent.Status.ShouldBe(PaymentIntentStatus.Pending, "the unit rolls back and §9.8 retries it whole");
        intent.DomainEvents.ShouldBeEmpty();
    }

    private sealed class FakeOrderStore : IPaymentOrderStore
    {
        public List<(OrderId Order, DateTimeOffset CancelledAt)> Cancelled { get; } = [];

        public Task RecordPlacedAsync(
            OrderId id,
            Guid customerId,
            decimal total,
            string currency,
            DateTimeOffset placedAt,
            IReadOnlyList<Guid> erasedUnder,
            CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task RecordCancelledAsync(OrderId id, DateTimeOffset cancelledAt, CancellationToken ct)
        {
            Cancelled.Add((id, cancelledAt));
            return Task.CompletedTask;
        }

        public Task<PaymentOrderRecord?> LockAsync(OrderId id, CancellationToken ct) =>
            throw new NotSupportedException("The stamp is this path's lock; it reads no record.");

        public Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task<int> AnonymiseOrderAsync(OrderId id, Guid customerId, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");
    }

    // Holds a reference to the order store so a call made before the stamp is
    // taken can be told apart from one made after.
    private sealed class FakeIntents(FakeOrderStore orders) : IPaymentIntentRepository
    {
        private readonly Dictionary<OrderId, PaymentIntent> _byOrder = [];

        public int GetCallsBeforeStamp { get; private set; }

        public void Seed(PaymentIntent intent) => _byOrder[intent.Id] = intent;

        public Task<PaymentIntent?> GetAsync(OrderId id, CancellationToken ct)
        {
            if (orders.Cancelled.Count == 0)
                GetCallsBeforeStamp++;

            return Task.FromResult(_byOrder.GetValueOrDefault(id));
        }

        public Task<OrderId?> FindOrderAsync(string channel, string reference, CancellationToken ct) =>
            throw new NotSupportedException("The cancellation path looks nothing up by reference.");

        public void Add(PaymentIntent intent) =>
            throw new NotSupportedException("The cancellation path creates no intent.");
    }

    private sealed class FakeRefunds : IRefundRepository
    {
        public HashSet<OrderId> Existing { get; } = [];

        public List<Refund> Added { get; } = [];

        public Task<bool> ExistsAsync(OrderId id, CancellationToken ct) => Task.FromResult(Existing.Contains(id));

        public void Add(Refund refund)
        {
            Added.Add(refund);
            Existing.Add(refund.Id);
        }
    }

    [Fact]
    public async Task The_void_goes_to_the_channel_the_intent_was_opened_on()
    {
        OrderId order = OrderId.New();
        _intents.Seed(PaymentIntent.Authorised(order, 42.10m, "EUR", "elsewhere", "psp_1", Now.AddMinutes(-1)));

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _channels.Asked.ShouldBe(["elsewhere"], "the default may since have moved to another provider");
    }

    private sealed class FakeProvider : IPaymentProvider
    {
        public List<VoidRequest> Voids { get; } = [];

        public Exception? VoidFault { get; set; }

        public List<RefundRequest> Refunds { get; } = [];

        public RefundResult RefundAnswer { get; set; } = new RefundResult.Succeeded();

        public Exception? RefundFault { get; set; }

        public Task<StartResult> StartAsync(StartRequest request, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task VoidAsync(VoidRequest request, CancellationToken ct)
        {
            if (VoidFault is not null)
                return Task.FromException(VoidFault);

            Voids.Add(request);
            return Task.CompletedTask;
        }

        public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct) => throw Unused();

        public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct) => throw Unused();

        public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct)
        {
            if (RefundFault is not null)
                return Task.FromException<RefundResult>(RefundFault);

            Refunds.Add(request);
            return Task.FromResult(RefundAnswer);
        }

        public Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct) => throw Unused();

        public Task<ProviderPayment?> FindAsync(string key, CancellationToken ct) => throw Unused();

        public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
            throw Unused();

        private static NotSupportedException Unused() => new("No handler under test calls this operation.");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
