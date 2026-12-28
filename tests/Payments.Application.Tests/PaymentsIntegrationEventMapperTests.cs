using Payments.Application;
using Common.Application;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

public class PaymentsIntegrationEventMapperTests
{
    private static readonly DateTimeOffset Raised = new(2026, 9, 18, 9, 0, 0, TimeSpan.Zero);

    private static IIntegrationEventMapper Mapper()
    {
        ServiceCollection services = new();
        services.AddPaymentsApplication(PaymentsHost.Api);
        return services
            .BuildServiceProvider()
            .CreateScope()
            .ServiceProvider
            .GetRequiredService<IIntegrationEventMapper>();
    }

    [Fact]
    public void An_authorisation_becomes_PaymentAuthorised_correlated_on_the_order()
    {
        OrderId order = OrderId.New();

        PaymentAuthorised contract = Mapper()
            .Map([new PaymentAuthorisedDomainEvent(order, "psp_1", 42.10m, "EUR", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentAuthorised>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value, "§9.6's saga correlates on the order");
        contract.Reference.ShouldBe("psp_1");
        contract.Amount.ShouldBe(42.10m);
        contract.Currency.ShouldBe("EUR");
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OnDelivery.ShouldBeFalse();
    }

    [Fact]
    public void A_payment_due_on_delivery_says_that_nothing_is_held()
    {
        Mapper()
            .Map([new PaymentAuthorisedDomainEvent(OrderId.New(), "ord_1", 42.10m, "EUR", Raised, OnDelivery: true)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentAuthorised>()
            .OnDelivery
            .ShouldBeTrue();
    }

    [Fact]
    public void A_decline_becomes_PaymentDeclined_with_its_reason()
    {
        OrderId order = OrderId.New();

        PaymentDeclined contract = Mapper()
            .Map([new PaymentDeclinedDomainEvent(order, "order_cancelled", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentDeclined>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Reason.ShouldBe("order_cancelled");
    }

    [Fact]
    public void A_refund_becomes_PaymentRefunded_correlated_on_the_order()
    {
        OrderId order = OrderId.New();

        RefundId refund = RefundId.New();

        PaymentRefunded contract = Mapper()
            .Map([new PaymentRefundedDomainEvent(order, refund, "default", "psp_1", 42.10m, "EUR", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentRefunded>();

        contract.OrderId.ShouldBe(order.Value);
        contract.RefundId.ShouldBe(refund.Value, "ADR-258: a consumer tells one refund of an order from the next");
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Reference.ShouldBe("psp_1");
        contract.Amount.ShouldBe(42.10m);
        contract.Currency.ShouldBe("EUR");
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.Channel.ShouldBe("default");
        contract.Lines.ShouldBeNull("ADR-361: a refund whose sender named no line is by amount");
    }

    [Fact]
    public void A_refunds_lines_reach_its_contract_as_they_were_named()
    {
        // The four places a decimal(19,4) column gives back.
        Guid line = Guid.CreateVersion7();
        PaymentRefundedDomainEvent refunded = new(
            OrderId.New(),
            RefundId.New(),
            "wallet",
            "psp_1",
            42.10m,
            "EUR",
            Raised,
            [new(line, 1.5m, 40.1000m)]);

        PaymentRefunded contract = Mapper()
            .Map([refunded])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentRefunded>();

        RefundedLine named = contract.Lines.ShouldNotBeNull().ShouldHaveSingleItem();
        named.ShouldBe(new RefundedLine(line, 1.5m, 40.10m));
        named.Amount.Scale.ShouldBe((byte)2, "ADR-067: an amount travels at its currency's exponent");
    }

    [Fact]
    public void A_failed_refund_becomes_PaymentRefundFailed_with_its_refund_and_reason()
    {
        OrderId order = OrderId.New();
        RefundId refund = RefundId.New();

        PaymentRefundFailed contract = Mapper()
            .Map([new PaymentRefundFailedDomainEvent(order, refund, "refund_window_closed", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentRefundFailed>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.RefundId.ShouldBe(refund.Value);
        contract.Reason.ShouldBe("refund_window_closed");
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public void A_refund_that_settled_names_the_attempt_that_had_ended(int? ended)
    {
        OrderId order = OrderId.New();
        RefundId refund = RefundId.New();

        IReadOnlyList<object> contracts = Mapper()
            .Map(
                [
                    new PaymentRefundedDomainEvent(
                        order,
                        refund,
                        "default",
                        "psp_1",
                        42.10m,
                        "EUR",
                        Raised,
                        EndedAttempt: ended),
                    new PaymentRefundFailedDomainEvent(order, refund, "refused", Raised, EndedAttempt: ended)
                ]);

        contracts.OfType<PaymentRefunded>().ShouldHaveSingleItem().EndedAttempt.ShouldBe(ended);
        contracts.OfType<PaymentRefundFailed>().ShouldHaveSingleItem().EndedAttempt.ShouldBe(ended);
    }

    [Fact]
    public void A_payment_after_a_cancellation_becomes_its_contract_correlated_on_the_order()
    {
        OrderId order = OrderId.New();

        PaymentReportedAfterCancellation contract = Mapper()
            .Map([new PaymentReportedAfterCancellationDomainEvent(order, "psp_1", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentReportedAfterCancellation>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Reference.ShouldBe("psp_1");
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void A_capture_states_what_goes_back_at_once_only_where_something_does()
    {
        var capture = new PaymentCapturedDomainEvent(OrderId.New(), "default", "psp_1", 42.10m, "EUR", Raised);

        PaymentCaptured[] contracts =
        [
            .. Mapper().Map([capture, capture with { Returning = 2.5000m }]).Cast<PaymentCaptured>()
        ];

        contracts[0].Returning.ShouldBeNull();
        contracts[1].Returning.ShouldBe(2.50m);
        contracts[1].Returning!.Value.Scale.ShouldBe((byte)2, "ADR-067: an amount travels at its currency's exponent");
    }

    [Fact]
    public void A_capture_reaches_its_contract_with_what_was_taken_at_the_currencys_exponent()
    {
        OrderId order = OrderId.New();

        PaymentCaptured contract = Mapper()
            .Map([new PaymentCapturedDomainEvent(order, "default", "psp_1", 40.1000m, "EUR", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentCaptured>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Reference.ShouldBe("psp_1");
        contract.Amount.ShouldBe(40.10m);
        contract.Amount.Scale.ShouldBe((byte)2, "ADR-067: an amount travels at its currency's exponent");
        contract.Currency.ShouldBe("EUR");
        contract.Channel.ShouldBe("default");
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void A_failed_capture_reaches_its_contract_with_the_order_and_the_reason()
    {
        OrderId order = OrderId.New();

        PaymentCaptureFailed contract = Mapper()
            .Map([new PaymentCaptureFailedDomainEvent(order, "capture_expired", Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentCaptureFailed>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Reason.ShouldBe("capture_expired");
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void An_action_reaches_its_contract_with_the_kind_and_the_expiry_alone()
    {
        OrderId order = OrderId.New();
        DateTimeOffset expires = Raised.AddMinutes(15);

        PaymentActionRequired contract = Mapper()
            .Map([new PaymentActionRequiredDomainEvent(order, "redirect", expires, Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentActionRequired>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Kind.ShouldBe("redirect");
        contract.ExpiresAt.ShouldBe(expires);
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void One_commit_raising_all_three_stages_each_events_own_contract()
    {
        // Mapped together, each event reaches its own contract, none swallowed and none duplicated.
        OrderId order = OrderId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new PaymentAuthorisedDomainEvent(order, "psp_1", 42.10m, "EUR", Raised),
                new PaymentDeclinedDomainEvent(order, "card_declined", Raised),
                new PaymentRefundedDomainEvent(order, RefundId.New(), "default", "psp_1", 42.10m, "EUR", Raised)
            ]);

        mapped.Select(c => c.GetType()).ShouldBe(
            [typeof(PaymentAuthorised), typeof(PaymentDeclined), typeof(PaymentRefunded)],
            ignoreOrder: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_supplement_due_on_delivery_says_that_nothing_is_held(bool onDelivery)
    {
        Mapper()
            .Map(
                [
                    new PaymentAuthorisedDomainEvent(
                        OrderId.New(),
                        "ord_1-1",
                        5.2m,
                        "EUR",
                        Raised,
                        OnDelivery: onDelivery,
                        Sequence: 1)
                ])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<SupplementaryPaymentAuthorised>()
            .OnDelivery
            .ShouldBe(onDelivery);
    }

    [Fact]
    public void A_supplements_verdicts_have_contracts_of_their_own()
    {
        // ADR-372: the saga reads the first payment's verdict as the order's, and must not hear a supplement's.
        OrderId order = OrderId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new PaymentAuthorisedDomainEvent(order, "psp_1", 5.2m, "EUR", Raised, Sequence: 1),
                new PaymentDeclinedDomainEvent(order, "card_declined", Raised, Sequence: 2)
            ]);

        SupplementaryPaymentAuthorised authorised = mapped[0].ShouldBeOfType<SupplementaryPaymentAuthorised>();
        authorised.OrderId.ShouldBe(order.Value);
        authorised.CorrelationId.ShouldBe(order.Value);
        authorised.Sequence.ShouldBe(1);
        authorised.Reference.ShouldBe("psp_1");
        authorised.Amount.ShouldBe(5.20m);
        authorised.Currency.ShouldBe("EUR");
        authorised.OccurredAt.ShouldBe(Raised);

        SupplementaryPaymentDeclined declined = mapped[1].ShouldBeOfType<SupplementaryPaymentDeclined>();
        declined.OrderId.ShouldBe(order.Value);
        declined.CorrelationId.ShouldBe(order.Value);
        declined.Sequence.ShouldBe(2);
        declined.Reason.ShouldBe("card_declined");
        declined.OccurredAt.ShouldBe(Raised);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(2, 2)]
    public void Every_other_event_names_its_payment_where_it_is_not_the_first(int sequence, int? stated)
    {
        OrderId order = OrderId.New();
        RefundId refund = RefundId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new PaymentActionRequiredDomainEvent(order, "redirect", Raised, Raised, Sequence: sequence),
                new PaymentCapturedDomainEvent(order, "default", "psp_1", 1m, "EUR", Raised, Sequence: sequence),
                new PaymentCaptureFailedDomainEvent(order, "capture_expired", Raised, Sequence: sequence),
                new PaymentRefundedDomainEvent(
                    order,
                    refund,
                    "default",
                    "psp_1",
                    1m,
                    "EUR",
                    Raised,
                    Sequence: sequence),
                new PaymentRefundFailedDomainEvent(order, refund, "refund_window_closed", Raised, Sequence: sequence)
            ]);

        mapped.Count.ShouldBe(5);
        mapped
            .Select(c => (int?)c.GetType().GetProperty("Sequence")!.GetValue(c))
            .ShouldAllBe(s => s == stated);
    }

    [Fact]
    public void An_ended_attempt_reaches_its_contract()
    {
        OrderId order = OrderId.New();

        PaymentAttemptEnded contract = Mapper()
            .Map([new PaymentAttemptEndedDomainEvent(order, 2, Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentAttemptEnded>();

        contract.OrderId.ShouldBe(order.Value);
        contract.CorrelationId.ShouldBe(order.Value);
        contract.Attempt.ShouldBe(2);
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(-1, 2, null)]
    [InlineData(2, null, 2)]
    public void An_action_names_its_attempt_from_the_second_and_no_sequence_below_zero(
        int sequence,
        int? attempt,
        int? stated)
    {
        PaymentActionRequired contract = Mapper()
            .Map([new PaymentActionRequiredDomainEvent(OrderId.New(), "redirect", Raised, Raised, sequence)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentActionRequired>();

        contract.Attempt.ShouldBe(attempt);
        contract.Sequence.ShouldBe(stated);
    }

    [Fact]
    public void No_contract_carries_a_sequence_below_zero()
    {
        OrderId order = OrderId.New();
        RefundId refund = RefundId.New();
        const int second = -1;

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new PaymentAuthorisedDomainEvent(order, "psp_1", 1m, "EUR", Raised, Sequence: second),
                new PaymentDeclinedDomainEvent(order, "card_declined", Raised, Sequence: second),
                new PaymentActionRequiredDomainEvent(order, "redirect", Raised, Raised, Sequence: second),
                new PaymentCapturedDomainEvent(order, "default", "psp_1", 1m, "EUR", Raised, Sequence: second),
                new PaymentCaptureFailedDomainEvent(order, "capture_expired", Raised, Sequence: second),
                new PaymentRefundedDomainEvent(
                    order,
                    refund,
                    "default",
                    "psp_1",
                    1m,
                    "EUR",
                    Raised,
                    Sequence: second),
                new PaymentRefundFailedDomainEvent(order, refund, "refund_window_closed", Raised, Sequence: second)
            ]);

        mapped.Count.ShouldBe(7);
        mapped
            .Select(c => (int?)c.GetType().GetProperty("Sequence")?.GetValue(c))
            .ShouldAllBe(s => s == null);
    }

    [Fact]
    public void An_unregistered_domain_event_reaches_no_contract()
    {
        // §9.3's allow-list read from the other side: absence from the registry
        // is what keeps a domain event off the bus, and it is not an error.
        Mapper()
            .Map([new UnpublishedDomainEvent(Raised)])
            .ShouldBeEmpty("an unregistered domain event is local-only, and that is not an error");
    }

    private sealed record UnpublishedDomainEvent(DateTimeOffset OccurredAt) : IDomainEvent;
}
