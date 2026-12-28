using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Shipping.TestSupport;

namespace Shipping.Worker.Tests;

/// <summary>A host with no deadline on a hop, since a starved server past one is asked again (§9.7).</summary>
internal sealed class PatientFactory(
    string carrierBaseUrl = ShippingWorkerFactory.UnreachableCarrier,
    string addressSourceBaseUrl = ShippingWorkerFactory.UnreachableAddressSource)
    : ShippingWorkerFactory(
        Unreachable.Sql,
        Unreachable.Rabbit,
        carrierBaseUrl,
        addressSourceBaseUrl: addressSourceBaseUrl)
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // The generators, as Timeout is range-checked.
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
            {
                options.AttemptTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
                options.TotalRequestTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
            });
            services.LiftAddressDeadline();
        });
    }
}
