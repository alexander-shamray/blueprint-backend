using System.Collections.Frozen;
using System.Diagnostics.Metrics;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.Options;
using InterceptorRegistration = Grpc.Net.ClientFactory.InterceptorRegistration;

namespace Platform.Composite;

/// <summary>ADR-227's answer in process to a gRPC call naming a method that a host of this process maps.</summary>
/// <remarks>One per composite host: it joins every host's clients as the host is built, and reads what each
/// host maps once all are (ADR-227). A call before then, or to a method none maps, goes over the wire.</remarks>
public sealed class InProcessGrpc : IDisposable
{
    /// <summary>The key that sends every call over the wire when false, read a call; absent is true.</summary>
    public const string EnabledKey = "Composite:InProcessGrpc";

    public const string MeterName = "Platform.Composite";

    /// <summary>The count of calls a host's clients made, by <see cref="RouteTag"/>.</summary>
    public const string CallsInstrument = "composite.grpc.calls";

    public const string RouteTag = "route";
    public const string InProcessRoute = "in-process";
    public const string WireRoute = "wire";
    public const string MethodTag = "rpc.method";
    public const string CallerTag = "caller";

    private readonly IConfiguration _configuration;
    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _calls;
    private volatile FrozenDictionary<string, InProcessMethod> _methods =
        FrozenDictionary<string, InProcessMethod>.Empty;

    public InProcessGrpc(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration[EnabledKey] is { } set && !bool.TryParse(set, out _))
            throw new InvalidOperationException($"'{EnabledKey}' is '{set}', and is true or false (ADR-227).");

        _configuration = configuration;
        _calls = _meter.CreateCounter<long>(
            CallsInstrument,
            unit: "{call}",
            description: "gRPC calls a host's client made, answered in process or sent over the wire.");
    }

    /// <summary>This instance's meter, which a listener tells from another composite host's by reference.</summary>
    public Meter Meter => _meter;

    /// <summary>Every gRPC method the built hosts map, by its full name.</summary>
    public IReadOnlyDictionary<string, InProcessMethod> Methods => _methods;

    public bool Enabled => !bool.TryParse(_configuration[EnabledKey], out bool enabled) || enabled;

    /// <summary>Adds the interceptor to every gRPC client <paramref name="services"/> registers, by any name.</summary>
    public void Join(string host, IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The marker's options, for a host that registers no HTTP client and so has none.
        services.AddOptions();
        services.AddSingleton<IConfigureOptions<GrpcClientFactoryOptions>>(new EveryClient(this, host));
    }

    /// <summary>Reads what each built host maps, from the endpoints its own <c>Build</c> declared.</summary>
    public void Map(IEnumerable<KeyValuePair<string, WebApplication>> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);

        Dictionary<string, InProcessMethod> found = new(StringComparer.Ordinal);
        foreach ((string name, WebApplication host) in hosts)
        {
            IEnumerable<Endpoint> endpoints = ((IEndpointRouteBuilder)host).DataSources.SelectMany(s => s.Endpoints);
            foreach (Endpoint endpoint in endpoints)
            {
                if (endpoint.Metadata.GetMetadata<GrpcMethodMetadata>() is not { } mapped)
                    continue;

                if (found.TryGetValue(mapped.Method.FullName, out InProcessMethod? other))
                {
                    throw new InvalidOperationException(
                        $"Hosts '{other.Host}' and '{name}' both map {mapped.Method.FullName}, and a call in " +
                        "process has one owner (ADR-227).");
                }

                found.Add(mapped.Method.FullName, InProcessMethod.Of(name, host, endpoint, mapped));
            }
        }

        _methods = found.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public void Dispose() => _meter.Dispose();

    /// <summary>The method that answers a call in process, or null for the wire; the call is counted either way.</summary>
    internal InProcessMethod? Route(string caller, IMethod called)
    {
        InProcessMethod? method =
            Enabled && _methods.TryGetValue(called.FullName, out InProcessMethod? mapped) && mapped.Answerable
                ? mapped
                : null;

        _calls.Add(
            1,
            new KeyValuePair<string, object?>(RouteTag, method is null ? WireRoute : InProcessRoute),
            new KeyValuePair<string, object?>(MethodTag, called.FullName),
            new KeyValuePair<string, object?>(CallerTag, caller));

        return method;
    }

    // A configuration of every name, which is what reaches a client registered after this and one created by name.
    private sealed class EveryClient(InProcessGrpc grpc, string host) : IConfigureNamedOptions<GrpcClientFactoryOptions>
    {
        public void Configure(GrpcClientFactoryOptions options) => Configure(Options.DefaultName, options);

        public void Configure(string? name, GrpcClientFactoryOptions options) =>
            options.InterceptorRegistrations.Add(
                new InterceptorRegistration(
                    InterceptorScope.Channel,
                    caller => new InProcessInterceptor(grpc, host, name ?? Options.DefaultName, caller)));
    }
}
