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
    private readonly RecordingRefunds _refunds = new();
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
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "psp_1", Now.AddHours(-1));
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
        refund.Id.ShouldBe(new RefundId(RefundRequest.CancellationRefundId(order.Value)));
        refund.Kind.ShouldBe(RefundKind.Refund);
        refund.Status.ShouldBe(RefundStatus.Succeeded);
        refund.Amount.ShouldBe(40m);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(order, refund.Id, "default", "psp_1", 40m, "EUR", Now));
    }

    [Fact]
    public async Task A_cancellation_delivered_again_finds_its_refund_and_asks_nobody()
    {
        OrderId order = OrderId.New();
        Captured(order);
        _provider.RefundAnswer = new RefundResult.Accepted();
        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Refunds.Count.ShouldBe(1);
        _refunds.Added.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_captured_intent_an_operator_refunded_in_part_is_refunded_for_the_rest()
    {
        // ADR-258: what is refundable is what was taken less every refund that has not failed.
        OrderId order = OrderId.New();
        Captured(order, taken: 40m);
        _refunds.Seed(Refund.Requested(
            RefundId.New(), PaymentIntentId.First(order), "psp_1", 15m, "EUR", "goodwill", Now));
        Refund failed = Refund.Requested(
            RefundId.New(), PaymentIntentId.First(order), "psp_1", 30m, "EUR", "goodwill", Now);
        failed.Fail("refused", Now).ShouldBeTrue();
        _refunds.Seed(failed);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(25m);
        _refunds.Added.ShouldHaveSingleItem().Amount.ShouldBe(25m);
    }

    [Fact]
    public async Task A_captured_intent_already_refunded_in_full_is_not_refunded_again()
    {
        OrderId order = OrderId.New();
        Captured(order);
        _refunds.Seed(Refund.Requested(
            RefundId.New(), PaymentIntentId.First(order), "psp_1", 42.10m, "EUR", "goodwill", Now));

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Refunds.ShouldBeEmpty("money returned or on its way is not returned twice");
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refund_the_provider_only_accepts_is_a_row_that_waits_and_owes_a_check()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = Captured(order);
        _provider.RefundAnswer = new RefundResult.Accepted();

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldHaveSingleItem();
        Refund refund = _refunds.Added.ShouldHaveSingleItem();
        refund.Status.ShouldBe(RefundStatus.Accepted);
        refund.DomainEvents.ShouldBeEmpty("ADR-258: PaymentRefunded waits for the money");
        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.NextCheckAt.ShouldBe(Now, "the loop settles it where no notification does");
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refund_the_provider_declines_is_a_failed_row_and_a_report_for_a_person()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = Captured(order);
        _provider.RefundAnswer = new RefundResult.Declined("refund_window_closed");

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        Refund refund = _refunds.Added.ShouldHaveSingleItem();
        refund.Status.ShouldBe(RefundStatus.Failed);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundFailedDomainEvent(order, refund.Id, "refund_window_closed", Now));
        intent.NextCheckAt.ShouldBeNull();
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
        _intents.Seed(PaymentIntent.Authorised(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-1)));

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _orders.Cancelled.ShouldBe([(order, Now)]);
        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(PaymentIntentId.First(order).Key, "psp_1"));

        Refund refund = _refunds.Added.ShouldHaveSingleItem();
        refund.Kind.ShouldBe(RefundKind.Void);
        refund.Id.ShouldBe(new RefundId(order.Value));
        refund.Reference.ShouldBe("psp_1");
        refund.Amount.ShouldBe(42.10m);
        refund.Currency.ShouldBe("EUR");
        refund.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentRefundedDomainEvent>();
    }

    [Fact]
    public async Task An_intent_already_refunded_is_not_voided_twice()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-1));
        _intents.Seed(intent);
        _refunds.Seed(Refund.Voided(intent, Now.AddSeconds(-5)));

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
        _intents.Seed(PaymentIntent.Declined(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "card_declined", Now));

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
        _intents.Seed(PaymentIntent.Authorised(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-1)));
        _provider.VoidFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Handler().HandleAsync(
                new RecordOrderCancelledCommand(order.Value, Now),
                TestContext.Current.CancellationToken));
        _refunds.Added.ShouldBeEmpty("the unit rolls back and §9.8 retries it whole");
    }

    private PaymentIntent AwaitingCustomer(OrderId order)
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", Now.AddMinutes(-1));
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

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(PaymentIntentId.First(order).Key, "psp_1"));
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
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", Now.AddMinutes(-1));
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
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", Now.AddMinutes(-1));
        intent.MarkUnreturned("psp_1");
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
            decimal authorisationAmount,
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

        public Task RecordDispatchedAsync(OrderId id, DateTimeOffset dispatchedAt, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task RecordSupplementAsync(
            PaymentIntentId payment,
            decimal amount,
            string currency,
            CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task ApplySupplementAsync(PaymentIntentId payment, int revision, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task CloseSupplementAsync(PaymentIntentId payment, DateTimeOffset closedAt, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task RecordAmendedAsync(
            OrderId id,
            int revision,
            decimal total,
            string currency,
            CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");

        public Task<int> AnonymiseOrderAsync(OrderId id, Guid customerId, CancellationToken ct) =>
            throw new NotSupportedException("Not exercised on the cancellation path.");
    }

    // Holds a reference to the order store so a call made before the stamp is
    // taken can be told apart from one made after.
    private sealed class FakeIntents(FakeOrderStore orders) : IPaymentIntentRepository
    {
        private readonly List<PaymentIntent> _seeded = [];

        public int GetCallsBeforeStamp { get; private set; }

        public void Seed(PaymentIntent intent) => _seeded.Add(intent);

        public Task<PaymentIntent?> GetAsync(PaymentIntentId id, CancellationToken ct) =>
            throw new NotSupportedException("The cancellation path reads every payment of the order.");

        public Task<IReadOnlyList<PaymentIntent>> ListAsync(OrderId order, CancellationToken ct)
        {
            if (orders.Cancelled.Count == 0)
                GetCallsBeforeStamp++;

            return Task.FromResult<IReadOnlyList<PaymentIntent>>(
                [.. _seeded.Where(i => i.Order == order).OrderBy(i => i.Sequence)]);
        }

        public Task<PaymentIntentId?> FindAsync(string channel, string reference, CancellationToken ct) =>
            throw new NotSupportedException("The cancellation path looks nothing up by reference.");

        public void Add(PaymentIntent intent) =>
            throw new NotSupportedException("The cancellation path creates no intent.");
    }

    [Fact]
    public async Task A_payment_due_on_delivery_has_nothing_to_release_or_return()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order), 42.10m, "EUR", "cash", Now.AddHours(-1));
        intent.ConfirmOnDelivery("ord_1", Now.AddHours(-1)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);

        await Handler().HandleAsync(
            new RecordOrderCancelledCommand(order.Value, Now),
            TestContext.Current.CancellationToken);

        _provider.Voids.ShouldBeEmpty();
        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery, "a late collection must still find it");
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_void_goes_to_the_channel_the_intent_was_opened_on()
    {
        OrderId order = OrderId.New();
        _intents.Seed(PaymentIntent.Authorised(
            PaymentIntentId.First(order), 42.10m, "EUR", "elsewhere", "psp_1", Now.AddMinutes(-1)));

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
