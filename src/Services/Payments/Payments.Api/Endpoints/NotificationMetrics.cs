using System.Diagnostics.Metrics;

namespace Payments.Api.Endpoints;

/// <summary>Requests to the notification ingress, by channel and by what they were answered (ADR-241).</summary>
/// <remarks>A fact about a channel's traffic, not an order, so §13.3's claim rule does not reach it.</remarks>
public sealed class NotificationMetrics
{
    public const string MeterName = "Payments.Notifications";

    /// <summary>The channel tag of a request that named no configured channel: a tag is never caller's text.</summary>
    public const string UnknownChannel = "unknown";

    public const string Taken = "taken";
    public const string Refused = "refused";
    public const string UnknownReference = "unknown_reference";
    public const string Limited = "limited";

    private readonly Counter<long> _notifications;

    public NotificationMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _notifications = meter.CreateCounter<long>(
            "payments.notifications",
            unit: "{notification}",
            description: "Requests to the notification ingress, by channel and by what they were answered.");
    }

    /// <param name="channel">A configured name or <see cref="UnknownChannel"/>, never what a caller typed.</param>
    /// <param name="outcome">One of this class's four outcome codes.</param>
    public void Count(string channel, string outcome) =>
        _notifications.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));
}
