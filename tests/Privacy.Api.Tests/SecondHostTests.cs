using MassTransit;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Privacy.TestSupport;
using Shouldly;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>A host a test derives takes none of the fixture's deliveries.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SecondHostTests(ServiceFixture fixture)
{
    [Fact]
    public async Task A_derived_host_starts_no_bus_to_outlive_it_on_the_fixture_s_queue()
    {
        await using WebApplicationFactory<Program> derived = fixture.DeriveHost(_ => { });

        derived.Services.GetServices<IHostedService>().ShouldNotContain(
            service => service is MassTransitHostedService,
            "stopped before it is ready, MassTransit's bus starts anyway and takes the fixture's messages");
    }
}
