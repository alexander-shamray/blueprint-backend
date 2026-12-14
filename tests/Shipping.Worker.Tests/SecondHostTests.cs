using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shipping.TestSupport;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>A second host the fault tests start takes none of the fixture's deliveries.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SecondHostTests(ServiceFixture fixture)
{
    [Fact]
    public void A_second_host_starts_no_bus_on_the_fixture_s_queues()
    {
        using ShippingWorkerFactory second = fixture.NewWorkerHost(ShippingWorkerFactory.UnreachableCarrier);

        // Read from the host, since the broker lists a new consumer only seconds after its bus has started.
        second.Services.GetServices<IHostedService>().ShouldNotContain(
            service => service is MassTransitHostedService,
            "its consumers would take every other delivery out of the fixture's sight");
    }
}
