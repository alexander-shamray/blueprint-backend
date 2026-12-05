using System.Diagnostics;
using Common.Web;
using Microsoft.AspNetCore.Http.Features;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.StackExchangeRedis;

namespace Platform.Composite;

/// <summary>The host whose work started a span of the process's one provider, written on the span under
/// <see cref="Attribute"/> (ADR-237).</summary>
/// <remarks>A source is every host's (ADR-230), so a span carries nothing that says whose it is. The
/// execution context does, from each place a host's work enters it: its start and stop, its request pipeline
/// and its answer to a call in process (ADR-227).</remarks>
public static class SpanHost
{
    /// <summary>The name of §13.2's resource attribute, which a host in a process of its own exports the same
    /// value under.</summary>
    public const string Attribute = "service.name";

    private static readonly AsyncLocal<string?> Ambient = new();

    /// <summary>The name of the host the calling context works for, or null where it works for none.</summary>
    public static string? Current => Ambient.Value;

    /// <summary>The name <paramref name="host"/>'s own log and meter providers export under.</summary>
    public static string NameOf(WebApplication host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return ObservabilityExtensions.ServiceName(host.Configuration, host.Environment.ApplicationName);
    }

    /// <summary>Adds the entry of <paramref name="registrations"/>' host's request pipeline.</summary>
    public static void Join(IServiceCollection registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);

        // First, so no other filter's middleware runs before the request has its host.
        registrations.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, Requests>());
    }

    /// <summary>Runs <paramref name="work"/> as <paramref name="host"/>'s own, with whatever it starts.</summary>
    public static async Task WithinAsync(WebApplication host, Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        // An async method's change to the context ends with it, so the caller's is as it was.
        Ambient.Value = NameOf(host);

        await work();
    }

    /// <summary>What a command on one of <paramref name="host"/>'s Redis connections is written by.</summary>
    /// <remarks>Its span is started when the profiling session is drained, on a thread no host's context
    /// reaches, so the connection says whose it is (ADR-237).</remarks>
    public static void Enrich(StackExchangeRedisInstrumentationOptions options, WebApplication host)
    {
        ArgumentNullException.ThrowIfNull(options);

        string name = NameOf(host);
        options.Enrich = (span, _) => span.SetTag(Attribute, name);
    }

    internal static void Enter(string name) => Ambient.Value = name;

    /// <summary>Stamps a span as it starts, and leaves one no host's context started without the attribute.</summary>
    internal sealed class Stamp : BaseProcessor<Activity>
    {
        public override void OnStart(Activity data)
        {
            if (Ambient.Value is { } name)
                data.SetTag(Attribute, name);
        }
    }

    private sealed class Requests(IConfiguration configuration, IHostEnvironment environment) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                string name = ObservabilityExtensions.ServiceName(configuration, environment.ApplicationName);

                // The server's span was started before any middleware, so it is stamped here. Not awaited: the
                // context this leaves set is the connection's, which serves this host's requests alone.
                app.Use(following => request =>
                {
                    request.Features.Get<IHttpActivityFeature>()?.Activity.SetTag(Attribute, name);
                    Ambient.Value = name;

                    return following(request);
                });

                next(app);
            };
    }
}
