using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.OrderFulfilmentSagaHarness;

namespace Ordering.Application.Tests;

/// <summary>§9.6's timers as the scheduler delivers them, which it does late and never takes back (ADR-021).</summary>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaTimersTests
{
    [Fact]
    public async Task A_configured_stock_delay_expires_the_wait_by_itself()
    {
        // Nothing publishes the expiry: the scheduler does, after the two seconds configuration gave it, which is
        // the lever §14.1 hands a developer who cannot wait five minutes.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(
            new OrderFulfilmentTimeouts { StockTimeoutDelay = TimeSpan.FromSeconds(2) });
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));

            (await Sent<CancelOrder>(harness, m => m.OrderId == orderId && m.Reason == CancelReasons.StockTimeout))
                .ShouldBeTrue();
        }
    }

    [Fact]
    public async Task A_wait_whose_instant_has_passed_expires_at_once_and_names_that_instant()
    {
        DateTimeOffset ended = SagaContracts.Occurred.AddMinutes(30);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(
            clock: new SteppedClock(ended.AddMinutes(1)));
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer) with { PriceHeldUntil = ended });
            await Publish(harness, SagaContracts.StockReserved(orderId));

            (await Consumed<PaymentAuthorisationExpired>(harness, m => m.ArmedFor == ended)).ShouldBeTrue(
                "the expiry is delivered by the scheduler itself, and no test publishes it");
        }
    }

    [Fact]
    public async Task A_timeout_that_arrives_after_its_wait_has_ended_changes_nothing()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));
            await Publish(harness, SagaContracts.StockReserved(orderId));

            (await Sent<AuthorisePayment>(harness, m => m.OrderId == orderId)).ShouldBeTrue();

            await Publish(harness, new StockReservationExpired(orderId));

            (await NotYetSent<CancelOrder>(harness, m => m.OrderId == orderId)).ShouldBeFalse();

            // The decisions would refuse it, so no fault means the token dropped it before they were asked.
            ConsumeFaults<StockReservationExpired>(harness).ShouldHaveSingleItem().ShouldBeNull();
        }
    }
}
