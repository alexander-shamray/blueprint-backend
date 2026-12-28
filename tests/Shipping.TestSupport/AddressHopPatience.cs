using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Shipping.Infrastructure.Addresses;

namespace Shipping.TestSupport;

/// <summary>Lifts the address hop's bounds, since a starved server past one is asked again (§9.7).</summary>
public static class AddressHopPatience
{
    /// <summary>The attempt's and the total timeout, by their generators, as <c>Timeout</c> is range-checked.</summary>
    public static IServiceCollection LiftAddressTimeouts(this IServiceCollection services) =>
        services.PostConfigure<HttpStandardResilienceOptions>(
            AddressHop.ResilienceOptionsName,
            options =>
            {
                options.AttemptTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
                options.TotalRequestTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
            });

    /// <summary>The deadline each call carries, which is the one action its client has.</summary>
    public static IServiceCollection LiftAddressDeadline(this IServiceCollection services) =>
        services.PostConfigure<GrpcClientFactoryOptions>(
            AddressHop.ClientName,
            options => options.CallOptionsActions.Clear());
}
