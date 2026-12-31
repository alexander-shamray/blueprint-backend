using Common.Contracts.Inventory.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.OrderFulfilmentSagaHarness;

namespace Ordering.Application.Tests;

/// <summary>§9.6's saga given an event whose order has no instance: which are discarded and which fault.</summary>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaNoInstanceTests
{
    [Fact]
    public async Task A_cancellation_the_saga_itself_caused_finds_no_instance_and_is_discarded()
    {
        // The saga's own echo reaches a finalised instance, and faulting it would page on every cancellation.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));
            await Publish(harness, SagaContracts.StockReservationFailed(orderId));

            (await Sent<CancelOrder>(harness, m => m.OrderId == orderId && m.Reason == CancelReasons.OutOfStock))
                .ShouldBeTrue();

            OrderCancelled echo = SagaContracts.OrderCancelled(
                orderId,
                Customer,
                CancelReasons.OutOfStock,
                CancelOrigins.Workflow);
            await Publish(harness, echo);

            (await Consumed<OrderCancelled>(harness, m => m.MessageId == echo.MessageId)).ShouldBeTrue();

            ConsumeFaults<OrderCancelled>(harness).ShouldAllBe(e => e == null);
        }
    }

    [Theory]
    [InlineData("StockReserved")]
    [InlineData("StockReservationFailed")]
    [InlineData("PaymentDeclined")]
    [InlineData("StockReleased")]
    [InlineData("OrderConfirmed")]
    [InlineData("OrderPriceHoldExtended")]
    [InlineData("OrderPricesMoved")]
    [InlineData("PaymentAttemptEnded")]
    [InlineData("OrderPriceProposed")]
    [InlineData("OrderRepriced")]
    public async Task An_event_for_an_order_with_no_instance_is_discarded_in_silence(string name)
    {
        // Pins MassTransit's default for a missing instance: consumed cleanly and dropped.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            await Publish(harness, (dynamic)FulfilmentHappenings.All[name]);

            harness.Consumed.Select(_ => true, Spent()).ShouldHaveSingleItem().Exception.ShouldBeNull();
            harness.Sent.Select(_ => true, Spent()).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task A_despatch_after_the_saga_gave_up_waiting_for_one_still_marks_the_order_shipped()
    {
        // The parcel left after not_despatched ended the instance, and only this event says so (ADR-401).
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();
            ISagaStateMachineTestHarness<OrderFulfilmentSaga, OrderFulfilmentState> saga =
                harness.GetSagaStateMachineHarness<OrderFulfilmentSaga, OrderFulfilmentState>();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));
            await Publish(harness, SagaContracts.StockReserved(orderId));
            await Publish(harness, SagaContracts.PaymentAuthorised(orderId, "psp-ref-late"));
            await Publish(harness, SagaContracts.OrderConfirmed(orderId, Customer));
            (await saga.Exists(orderId, x => x.Confirmed)).ShouldNotBeNull();

            await Publish(harness, new DespatchExpired(orderId));
            (await saga.NotExists(orderId)).ShouldBeNull("the arrange half: the timeout finalised the instance");

            await Publish(harness, SagaContracts.ShipmentDispatched(orderId, "TRACK-LATE"));

            (await Sent<MarkOrderShipped>(harness, m => m.OrderId == orderId && m.TrackingNumber == "TRACK-LATE"))
                .ShouldBeTrue();
            ConsumeFaults<ShipmentDispatched>(harness).ShouldAllBe(e => e == null);
            (await saga.NotExists(orderId)).ShouldBeNull("the despatch starts no new instance");
        }
    }

    [Fact]
    public async Task An_authorisation_for_an_order_with_no_instance_faults_rather_than_vanishing()
    {
        // Safe to fault on provenance: Payments produces PaymentAuthorised, so it is never Ordering's own echo.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orphan = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.PaymentAuthorised(orphan, "auth-orphan"));

            (await Consumed<PaymentAuthorised>(harness, m => m.OrderId == orphan)).ShouldBeTrue();

            ConsumeFaults<PaymentAuthorised>(harness).ShouldContain(e => e is SagaException);
        }
    }

    [Fact]
    public async Task A_cancellation_this_workflow_did_not_cause_faults_when_no_instance_exists()
    {
        // Faulted into §9.8's retries, so a cancellation that overtook its OrderPlaced is not dropped.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orphan = Guid.CreateVersion7();

            await Publish(
                harness,
                SagaContracts.OrderCancelled(
                    orphan,
                    Customer,
                    CancelReasons.CustomerRequest,
                    CancelOrigins.User));

            (await Consumed<OrderCancelled>(harness, m => m.OrderId == orphan)).ShouldBeTrue();

            ConsumeFaults<OrderCancelled>(harness).ShouldContain(e => e is SagaException);
        }
    }

    [Fact]
    public async Task A_cancellation_carrying_this_workflows_own_reason_still_faults_if_it_did_not_cause_it()
    {
        // Reason is not the discriminator (§9.6): it is what somebody asserted, and Origin is what the path stamped.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orphan = Guid.CreateVersion7();

            await Publish(
                harness,
                SagaContracts.OrderCancelled(
                    orphan,
                    Customer,
                    CancelReasons.OutOfStock,
                    CancelOrigins.User));

            (await Consumed<OrderCancelled>(harness, m => m.OrderId == orphan)).ShouldBeTrue();

            ConsumeFaults<OrderCancelled>(harness).ShouldContain(e => e is SagaException);
        }
    }

    [Fact]
    public async Task A_cancellation_carrying_an_unknown_origin_faults_rather_than_being_discarded()
    {
        // What tells the allow-list from a deny-list that faults only on user.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orphan = Guid.CreateVersion7();

            await Publish(
                harness,
                SagaContracts.OrderCancelled(
                    orphan,
                    Customer,
                    CancelReasons.CustomerRequest,
                    origin: "operations_console"));

            (await Consumed<OrderCancelled>(harness, m => m.OrderId == orphan)).ShouldBeTrue();

            ConsumeFaults<OrderCancelled>(harness).ShouldContain(e => e is SagaException);
        }
    }

    [Fact]
    public async Task A_cancellation_published_before_the_origin_field_existed_is_discarded()
    {
        // An absent Origin is V1's permanent tolerance (§9.2).
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orphan = Guid.CreateVersion7();

            await Publish(
                harness,
                SagaContracts.OrderCancelled(orphan, Customer, CancelReasons.CustomerRequest, origin: null));

            (await Consumed<OrderCancelled>(harness, m => m.OrderId == orphan)).ShouldBeTrue();

            ConsumeFaults<OrderCancelled>(harness).ShouldAllBe(e => e == null);
        }
    }
}
