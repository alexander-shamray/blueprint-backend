using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V2;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.OrderFulfilmentSagaHarness;

namespace Ordering.Application.Tests;

/// <summary>§9.6's saga at <c>Initially</c>.</summary>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaInitiallyTests
{
    [Fact]
    public async Task Commands_are_sent_and_events_are_published()
    {
        // §9.6's distinction: a command published rather than sent reaches every subscriber of its type.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));

            // The positive first gives the negative a point in time to be false at.
            (await Sent<ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
            (await NotYetPublished<ReserveStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task The_order_lines_are_mapped_rather_than_forwarded()
    {
        // ReserveStock owns its line type, so versioning OrderPlaced does not version Inventory's command (§9.6).
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, SagaContracts.OrderPlaced(orderId, Customer));

            (await Sent<ReserveStock>(
                harness,
                m =>
                    m.OrderId == orderId &&
                    m.Lines.Count == 1 &&
                    m.Lines[0].ProductId == SagaContracts.Product &&
                    m.Lines[0].Quantity == 1.25m &&
                    m.Lines[0].LocationId == null))
                .ShouldBeTrue();
        }
    }

    [Fact]
    public async Task A_line_that_names_its_location_is_reserved_there()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync();
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();
            var location = Guid.CreateVersion7();
            OrderPlaced placed = SagaContracts.OrderPlaced(orderId, Customer);

            await Publish(harness, placed with { Lines = [placed.Lines[0] with { LocationId = location }] });

            (await Sent<ReserveStock>(
                harness,
                m => m.OrderId == orderId && m.Lines.Single().LocationId == location))
                .ShouldBeTrue();
        }
    }
}
