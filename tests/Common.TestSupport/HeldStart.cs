using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Common.TestSupport;

/// <summary>Starts a <c>WebApplicationFactory</c>'s host once the factory is listening for the outcome.</summary>
/// <remarks>
/// The entry point starts the host on a thread of its own, and one that refuses disposes the provider the factory
/// reads to listen (<see cref="IHostApplicationLifetime"/>), which loses the refusal.
/// </remarks>
public static class HeldStart
{
    /// <summary>The body of a factory's <c>CreateHost</c>; one on Kestrel names its address in its settings.</summary>
    public static IHost Create(IHostBuilder builder)
    {
        PipelineLimiters limiters = new();
        HeldLifetime lifetime = new(limiters);
        builder.ConfigureServices((context, services) =>
        {
            // The entry point's thread carries the factory in an AsyncLocal<T>, so a timer, a retry or a probe it
            // leaves running would hold a disposed host. Never restored here: the thread is the entry point's own.
            if (!ExecutionContext.IsFlowSuppressed())
                ExecutionContext.SuppressFlow();

            // Built once a process by the first client that dials, and on Windows it keeps that caller's context, a
            // test class's fixtures among them.
            _ = HttpClient.DefaultProxy;

            services
                .AddSingleton<IHostLifetime>(lifetime)
                .AddSingleton<IStartupFilter>(limiters)
                // No expiry means no timer; each one holds a disposed host for the handler's two minutes.
                .PostConfigureAll<HttpClientFactoryOptions>(o => o.HandlerLifetime = Timeout.InfiniteTimeSpan);

            if (NamesNoBroker(context.Configuration))
                RemoveBusStart(services);
        });

        IHost host = builder.Build();

        // Returns at its first wait, by which time it has read all it needs from the provider.
        Task started = host.StartAsync();
        lifetime.Release();
        started.GetAwaiter().GetResult();

        return host;
    }

    /// <summary>Whether the broker is under <c>.invalid</c>, which never resolves (RFC 2606).</summary>
    private static bool NamesNoBroker(IConfiguration configuration) =>
        Uri.TryCreate(configuration.GetConnectionString("RabbitMq"), UriKind.Absolute, out Uri? broker) &&
        broker.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Leaves the bus registered and never started.</summary>
    /// <remarks>
    /// A receive endpoint goes on retrying a broker it cannot reach after its host is disposed, and holds the host.
    /// The <see cref="IHostedService"/> is matched by name, as the gateway's tests reference no MassTransit.
    /// </remarks>
    private static void RemoveBusStart(IServiceCollection services)
    {
        foreach (ServiceDescriptor start in services
            .Where(d => d.ServiceType == typeof(IHostedService) &&
                d.ImplementationType?.FullName == "MassTransit.MassTransitHostedService")
            .ToList())
        {
            services.Remove(start);
        }
    }

    /// <summary>The test server's own lifetime, but for the wait before the start and what outlives the stop.</summary>
    private sealed class HeldLifetime(PipelineLimiters limiters) : IHostLifetime
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();

        public Task WaitForStartAsync(CancellationToken cancellationToken) =>
            _released.Task.WaitAsync(cancellationToken);

        /// <summary>Called once every hosted service has stopped, the server among them.</summary>
        public Task StopAsync(CancellationToken cancellationToken) => limiters.DisposeAsync();
    }

    /// <summary>Disposes the limiters <c>UseRateLimiter</c> builds, which the framework leaves running.</summary>
    /// <remarks>
    /// Each one's timer holds the middleware, and through its <see cref="RequestDelegate"/> the whole host. Nothing
    /// public reaches the limiter, so this walks the built pipeline from middleware to middleware.
    /// </remarks>
    private sealed class PipelineLimiters : IStartupFilter
    {
        private RequestDelegate? _pipeline;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(following => _pipeline = following);
            next(app);
        };

        public async Task DisposeAsync()
        {
            if (Interlocked.Exchange(ref _pipeline, null) is not { } pipeline)
                return;

            foreach (PartitionedRateLimiter<HttpContext> limiter in Reachable(pipeline))
                await limiter.DisposeAsync();
        }

        private static List<PartitionedRateLimiter<HttpContext>> Reachable(RequestDelegate pipeline)
        {
            List<PartitionedRateLimiter<HttpContext>> limiters = [];
            HashSet<object> seen = new(ReferenceEqualityComparer.Instance);
            Stack<object?> pending = new([pipeline.Target]);

            while (pending.TryPop(out object? holder))
            {
                if (holder is null || !seen.Add(holder))
                    continue;

                foreach (FieldInfo field in Fields(holder))
                {
                    switch (field.GetValue(holder))
                    {
                        case PartitionedRateLimiter<HttpContext> limiter:
                            limiters.Add(limiter);
                            break;
                        case Delegate following:
                            pending.Push(following.Target);
                            break;
                        // What a middleware delegates to, or one UseMiddleware's closure keeps as a plain object.
                        case { } value when field.FieldType == typeof(object) ||
                            Fields(value).Any(f => f.FieldType == typeof(RequestDelegate)):
                            pending.Push(value);
                            break;
                    }
                }
            }

            return limiters;
        }

        // Type by type, as reflection leaves a base class's private fields out of a derived type's.
        private static IEnumerable<FieldInfo> Fields(object holder)
        {
            for (Type? type = holder.GetType(); type is not null; type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    yield return field;
                }
            }
        }
    }
}
