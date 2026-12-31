using Grpc.Net.Client;
using Grpc.Net.Client.Balancer;
using Microsoft.Extensions.Hosting;

namespace Shipping.TestSupport;

/// <summary>The wait between a gRPC channel's dials, which ends them once the host has stopped.</summary>
/// <remarks>
/// The client factory never disposes a <see cref="GrpcChannel"/>, so one whose address nothing answers would dial, and
/// hold a disposed host, until the process ends.
/// </remarks>
internal sealed class StoppableBackoff(IHostApplicationLifetime lifetime) : IBackoffPolicyFactory, IBackoffPolicy
{
    public IBackoffPolicy Create() => this;

    /// <summary>The library's own first wait; the cancellation is what its connect loop ends on.</summary>
    public TimeSpan NextBackoff()
    {
        lifetime.ApplicationStopping.ThrowIfCancellationRequested();

        return TimeSpan.FromSeconds(1);
    }
}
