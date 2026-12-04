using System.Runtime.CompilerServices;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace Platform.Composite;

/// <summary>The process's default propagator, which reads each host's request as the default that host's own
/// <c>Build</c> left would (ADR-230).</summary>
/// <remarks>The default is one for the process and the gateway's <c>Build</c> sets it (ADR-083), so without
/// this every host would read a request as the edge does.</remarks>
public sealed class HostPropagator : TextMapPropagator
{
    private readonly TextMapPropagator _sdk;

    /// <param name="sdk">The SDK's own default, which a carrier that is no host's request is given.</param>
    public HostPropagator(TextMapPropagator sdk)
    {
        ArgumentNullException.ThrowIfNull(sdk);

        _sdk = sdk;
    }

    public override ISet<string>? Fields => _sdk.Fields;

    /// <summary>The default a process has before any host's <c>Build</c> has chosen another.</summary>
    public static TextMapPropagator SdkDefault()
    {
        // The SDK sets its default when it is first used, which in a host of its own is its Build.
        RuntimeHelpers.RunClassConstructor(typeof(Sdk).TypeHandle);

        return Propagators.DefaultTextMapPropagator is HostPropagator earlier
            ? earlier._sdk
            : Propagators.DefaultTextMapPropagator;
    }

    // A request going out carries no host, and the SDK's default writes what either choice would: the edge's
    // own writes the same trace context and holds no baggage to add, having read none.
    public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter) =>
        _sdk.Inject(context, carrier, setter);

    public override PropagationContext Extract<T>(
        PropagationContext context,
        T carrier,
        Func<T, string, IEnumerable<string>?> getter)
    {
        TextMapPropagator own =
            carrier is HttpRequest request &&
            request.HttpContext.RequestServices?.GetService<Choice>() is { } choice
                ? choice.Propagator
                : _sdk;

        // The request instrumentation reads nothing when the default is this type, leaving the request to the
        // hosting layer, and ADR-083's root trace rests on that: read here, the caller's context would win.
        return own is TraceContextPropagator ? context : own.Extract(context, carrier, getter);
    }

    /// <summary>The default one host's <c>Build</c> left, held in that host's container.</summary>
    public sealed record Choice(TextMapPropagator Propagator);
}
