using System.Diagnostics.Metrics;
using Payments.Application.Intents.TakeCapture;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>Captures that came to an end, by channel and by which end (ADR-261).</summary>
/// <remarks>Counted once an intent, after its unit commits: a later trigger changes nothing (§13.3).</remarks>
public sealed class CaptureMetrics
{
    public const string MeterName = "Payments.Captures";

    private readonly Counter<long> _captures;

    public CaptureMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _captures = meter.CreateCounter<long>(
            "payments.captures",
            unit: "{capture}",
            description: "Captures of an authorised payment, by channel and by what they came to.");
    }

    /// <param name="channel">The intent's own, a configured name.</param>
    /// <param name="outcome">One of <see cref="CaptureOutcome"/>'s codes, never a provider's reason.</param>
    public void Count(string channel, string outcome) =>
        _captures.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));
}
