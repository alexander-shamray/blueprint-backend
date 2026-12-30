using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Common.Web;

/// <summary>The three signals of §13.1, configured once for every service host (§13.2).</summary>
public static class ObservabilityExtensions
{
    /// <summary>The SDK's own variable, which AddService would otherwise overwrite (ADR-153).</summary>
    public const string ServiceNameKey = "OTEL_SERVICE_NAME";

    /// <summary>Framework categories logging a line per request or command, held at Warning (§13.4, ADR-159).</summary>
    /// <remarks>By subcategory, so the reasons for a 401 or a 403 still log (ADR-159).</remarks>
    public static IReadOnlyList<string> FrameworkCategories { get; } =
    [
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Routing",
        "Microsoft.AspNetCore.Http.Result",
        "Microsoft.EntityFrameworkCore.Database.Command",
        "System.Net.Http.HttpClient",
        "Yarp.ReverseProxy.Forwarder"
    ];

    public static IHostApplicationBuilder AddObservability(this IHostApplicationBuilder builder)
    {
        string assembly = builder.Environment.ApplicationName;
        string serviceName = ServiceName(builder.Configuration, assembly);
        string servicePrefix = ServicePrefix(assembly);

        // The only provider, because the redactor sees records in this pipeline and nowhere else (§13.4).
        builder.Logging.ClearProviders();

        // Wraps whatever scope provider is registered, so every provider's scopes are redacted (§13.4).
        RedactingScopeProvider.WrapScopesForRedaction(builder.Services);

        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;

            // §13.4's "never log a secret" rule, given a mechanism.
            logging.AddProcessor(new SensitiveDataRedactor());
        });

        // Each repeats what the request's span carries, at a rate that filled the LGTM container's log queue under
        // load (ADR-159). A code filter outranks a configured one of the same category, so a configured level skips it.
        IEnumerable<string> unconfigured =
            FrameworkCategories.Where(c => builder.Configuration[$"Logging:LogLevel:{c}"] is null);

        foreach (string category in unconfigured)
            builder.Logging.AddFilter(category, LogLevel.Warning);

        builder.Services
            .AddOpenTelemetry()
            .ConfigureResource(r => r.DescribeHost(serviceName, builder.Environment.EnvironmentName))
            .WithMetrics(m => m.SubscribeMeters(servicePrefix))
            .WithTracing(t => t.SubscribeSources())
            .UseOtlpExporter();

        return builder;
    }

    /// <summary>The <c>service.name</c> a host built from <paramref name="assembly"/> exports under.</summary>
    public static string ServiceName(IConfiguration configuration, string assembly)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // ADR-153's assistant release runs the BFF's image, and the canary selects its baseline by this name.
        return configuration[ServiceNameKey] is { } named && !string.IsNullOrWhiteSpace(named)
            ? named.Trim()
            : assembly;
    }

    /// <summary>The first segment of a host's assembly name, which names the meters its service owns.</summary>
    /// <remarks>"Catalog.Api" and "Catalog.Worker" both own "Catalog.*"; a name with no dot owns itself. The
    /// assembly's, since the meters are the code's whatever the release is called (ADR-153).</remarks>
    public static string ServicePrefix(string assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        return assembly.Split('.')[0];
    }

    /// <summary>The resource every signal of one exporter carries (§13.2).</summary>
    public static ResourceBuilder DescribeHost(this ResourceBuilder resource, string serviceName, string environment)
    {
        ArgumentNullException.ThrowIfNull(resource);

        KeyValuePair<string, object> deployment = new("deployment.environment", environment);

        return resource
            .AddService(serviceName, serviceVersion: BuildInfo.Version)
            .AddAttributes([deployment]);
    }

    /// <summary>The meters a host of the service <paramref name="servicePrefix"/> names exports (§13.2).</summary>
    /// <remarks>Apart from <see cref="AddObservability"/> so ADR-230's provider for a whole process subscribes to
    /// what each of its hosts would have, from this list and no second one.</remarks>
    public static MeterProviderBuilder SubscribeMeters(this MeterProviderBuilder meters, string servicePrefix)
    {
        ArgumentNullException.ThrowIfNull(meters);

        return meters
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation()
            // A condition whose meter is not registered here cannot fire (§13.6). A host exports its own
            // service's meters by prefix, so this block names no service (ADR-062).
            .AddMeter($"{servicePrefix}.*")

            // Shared names, not service-prefixed: the service.name resource attribute separates them.
            .AddMeter("Commerce.Requests")                     // §13.3, §13.7
            .AddMeter("Commerce.Messaging")                    // §13.3, §13.7
            .AddMeter("Commerce.Processes")                    // §13.6
            .AddMeter("MassTransit")
            // Receipts' transport, on trial.
            .AddMeter("Wolverine")
            // Publishes no meter at the pinned version; §13.6 records what the alert is owed.
            .AddMeter("Microsoft.Extensions.Caching.Hybrid")
            .AddMeter("StackExchange.Redis");
    }

    /// <summary>The sources a host's spans come from, for the same two callers (§13.2).</summary>
    /// <remarks>No SetSampler: the SDK's OTEL_TRACES_SAMPLER decides, and only the stress override sets it
    /// (ADR-160).</remarks>
    public static TracerProviderBuilder SubscribeSources(this TracerProviderBuilder tracing)
    {
        ArgumentNullException.ThrowIfNull(tracing);

        return tracing
            .AddAspNetCoreInstrumentation(o =>
                o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
            .AddHttpClientInstrumentation()
            // No options: SetDbQueryParameters would put raw values on the span, past §13.4's redactor (§13.2).
            .AddEntityFrameworkCoreInstrumentation()
            // Redis instrumentation lives in AddRedisConnections, beside the keyed connections (§13.2).
            .AddSource("MassTransit")
            .AddSource("Wolverine")
            // OutboxDispatcher.ActivitySourceName: the span that joins a staging request to its publish (§9.4).
            .AddSource("Commerce.Outbox")
            // StagedTrace.ClaimSourceName: a worker's pass over a row it claims, joined to the row's writer (§9.4).
            .AddSource("Commerce.Claims");
    }
}
