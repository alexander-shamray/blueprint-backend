using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Common.TestSupport;

/// <summary>Starts a <c>WebApplicationFactory</c>'s host once the factory is listening for the outcome.</summary>
/// <remarks>
/// The entry point starts the host on a thread of its own, and one that refuses disposes the provider the factory
/// reads to listen (<see cref="IHostApplicationLifetime"/>), which loses the refusal.
/// </remarks>
public static class HeldStart
{
    /// <summary>The body of a factory's <c>CreateHost</c>, unless it calls <c>UseKestrel</c>.</summary>
    public static IHost Create(IHostBuilder builder)
    {
        HeldLifetime lifetime = new();
        builder.ConfigureServices(services => services.AddSingleton<IHostLifetime>(lifetime));

        IHost host = builder.Build();

        // Returns at its first wait, by which time it has read all it needs from the provider.
        Task started = host.StartAsync();
        lifetime.Release();
        started.GetAwaiter().GetResult();

        return host;
    }

    /// <summary>The test server's own lifetime, which does nothing, but for the wait before anything starts.</summary>
    private sealed class HeldLifetime : IHostLifetime
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();

        public Task WaitForStartAsync(CancellationToken cancellationToken) =>
            _released.Task.WaitAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
