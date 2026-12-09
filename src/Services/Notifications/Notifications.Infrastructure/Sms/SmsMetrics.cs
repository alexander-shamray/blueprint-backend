using System.Diagnostics.Metrics;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Observability;

namespace Notifications.Infrastructure.Sms;

/// <summary>Attempts that met a failing SMS provider, by provider and cause, so a refused key reads apart.</summary>
/// <remarks>A fact about the provider, not a notification, so §13.3's claim rule does not reach it.</remarks>
public sealed class SmsMetrics
{
    /// <summary>The <c>provider</c> attribute's two values: the first provider, and the second (ADR-295).</summary>
    public const string Primary = "primary";

    public const string Fallback = "fallback";

    private readonly Counter<long> _unavailable;

    public SmsMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(OutboundMeter.Name);
        _unavailable = meter.CreateCounter<long>(
            "notifications.sms.unavailable",
            unit: "{attempt}",
            description: "SMS provider attempts that ended in a fault rather than an answer; the row backs off.");
    }

    public void Unavailable(SmsFault cause, string provider) =>
        _unavailable.Add(
            1,
            new KeyValuePair<string, object?>("cause", Cause(cause)),
            new KeyValuePair<string, object?>("provider", provider));

    // Spelled out rather than ToString(), so the attribute's vocabulary is this switch and not an enum's casing.
    private static string Cause(SmsFault cause) => cause switch
    {
        SmsFault.Transient => "transient",
        SmsFault.Credential => "credential",
        SmsFault.Rejected => "rejected",
        _ => "unknown"
    };
}
