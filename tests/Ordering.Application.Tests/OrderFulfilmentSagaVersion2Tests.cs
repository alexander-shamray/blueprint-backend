using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.OrderFulfilmentSagaHarness;
using InventoryV1 = Common.Contracts.Inventory.V1;
using InventoryV2 = Common.Contracts.Inventory.V2;
using OrderingV2 = Common.Contracts.Ordering.V2;

namespace Ordering.Application.Tests;

/// <summary>§9.6's saga on version 2 of the events it starts and confirms on (ADR-282).</summary>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaVersion2Tests
{
    [Fact]
    [Covers("Initial", "OrderPlacedV2")]
    public async Task A_version_2_placement_reserves_in_version_2_with_the_fraction_kept()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlacedV2(orderId, Customer));

            (await Sent<InventoryV2.ReserveStock>(
                harness,
                m =>
                    m.OrderId == orderId &&
                    m.Lines.Count == 1 &&
                    m.Lines[0].ProductId == SagaContracts.Product &&
                    m.Lines[0].Quantity == 1.25m))
                .ShouldBeTrue();
            (await NotYetSent<InventoryV1.ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();

            ISagaStateMachineTestHarness<OrderFulfilmentSaga, OrderFulfilmentState> saga = Saga(harness);
            (await saga.Exists(orderId, x => x.AwaitingStock)).ShouldNotBeNull();
            OrderFulfilmentState state = saga.Sagas.Contains(orderId).ShouldNotBeNull();
            state.Total.ShouldBe(SagaContracts.Total);
            state.Currency.ShouldBe(SagaContracts.Currency);
            state.StartedAt.ShouldBe(SagaContracts.Occurred);
        }
    }

    [Fact]
    [Covers("AwaitingConfirmation", "OrderConfirmedV2")]
    [Covers("Confirmed", "OrderConfirmedV2")]
    public async Task A_version_2_confirmation_confirms_and_a_second_is_absorbed()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            Guid orderId = await AwaitingConfirmationAsync(harness);

            await Publish(harness, SagaContracts.OrderConfirmedV2(orderId, Customer));
            (await Saga(harness).Exists(orderId, x => x.Confirmed)).ShouldNotBeNull();

            await Publish(harness, SagaContracts.OrderConfirmedV2(orderId, Customer));

            ConsumeFaults<OrderingV2.OrderConfirmed>(harness).ShouldAllBe(fault => fault == null);
            (await Saga(harness).Exists(orderId, x => x.Confirmed)).ShouldNotBeNull();
        }
    }

    [Fact]
    [Covers("Compensating", "OrderConfirmedV2")]
    public async Task A_version_2_confirmation_after_compensation_began_escalates()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            Guid orderId = await AwaitingConfirmationAsync(harness);
            await Publish(
                harness,
                SagaContracts.OrderCancelled(orderId, Customer, CancelReasons.CustomerRequest));
            (await Saga(harness).Exists(orderId, x => x.Compensating)).ShouldNotBeNull();

            await Publish(harness, SagaContracts.OrderConfirmedV2(orderId, Customer));

            (await Sent<FlagOrderForReview>(
                harness,
                m => m.OrderId == orderId && m.Reason == ReviewReasons.CancelledAfterConfirmation))
                .ShouldBeTrue();
        }
    }

    private static ISagaStateMachineTestHarness<OrderFulfilmentSaga, OrderFulfilmentState> Saga(
        ITestHarness harness) =>
        harness.GetSagaStateMachineHarness<OrderFulfilmentSaga, OrderFulfilmentState>();

    private static async Task<Guid> AwaitingConfirmationAsync(ITestHarness harness)
    {
        var orderId = Guid.CreateVersion7();

        await Publish(harness, SagaContracts.OrderPlacedV2(orderId, Customer));
        (await Sent<InventoryV2.ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
        await Publish(harness, SagaContracts.StockReserved(orderId));
        (await Sent<AuthorisePayment>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
        await Publish(harness, SagaContracts.PaymentAuthorised(orderId, "psp-ref-v2"));
        (await Sent<ConfirmOrder>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
        (await Saga(harness).Exists(orderId, x => x.AwaitingConfirmation)).ShouldNotBeNull();

        return orderId;
    }
}
