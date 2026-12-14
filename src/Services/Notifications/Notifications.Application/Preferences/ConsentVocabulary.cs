using Notifications.Application.Rendering;

namespace Notifications.Application.Preferences;

/// <summary>ADR-120's closed key: the topics the preferences read lists and the channels each is sent on.</summary>
/// <remarks>
/// Every topic is a service topic today, one per order event; a promotional class is a new ADR before it is a value
/// here (ADR-053 rule 4), and the class is what decides a pair's default.
/// </remarks>
public static class ConsentVocabulary
{
    public const string Email = "email";

    public const string Push = "push";

    public const string Sms = "sms";

    /// <summary>The widest topic name, the journal's column width.</summary>
    public const int MaxTopicLength = 64;

    /// <summary>The widest channel name, the journal's column width.</summary>
    public const int MaxChannelLength = 8;

    /// <summary>The <c>azp</c> claim a write is recorded under: a Keycloak client id, at most 255 characters.</summary>
    public const int MaxClientLength = 255;

    public static readonly IReadOnlyList<string> Channels = [Email, Push, Sms];

    /// <summary>The order events, each a service message, named by its template key.</summary>
    public static readonly IReadOnlyList<string> ServiceTopics =
    [
        TemplateKeys.OrderPlaced,
        TemplateKeys.OrderConfirmed,
        TemplateKeys.OrderAmendmentProposed,
        TemplateKeys.OrderPacked,
        TemplateKeys.OrderCancelled,
        TemplateKeys.PaymentDeclined,
        TemplateKeys.PaymentRefunded,
        TemplateKeys.ShipmentDispatched,
        TemplateKeys.ShipmentDelivered
    ];

    /// <summary>Every topic, in the order the preferences read lists them.</summary>
    public static IReadOnlyList<string> Topics => ServiceTopics;

    public static bool IsTopic(string? topic) => topic is not null && Topics.Contains(topic);

    public static bool IsChannel(string? channel) => channel is not null && Channels.Contains(channel);

    /// <summary>A service topic defaults on, on every channel; any other class defaults off, always.</summary>
    public static bool IsService(string topic) => ServiceTopics.Contains(topic);

    /// <summary>A topic no preference switches off, in any deployment: one that asks for an answer (ADR-336).</summary>
    public static bool IsAlwaysSent(string topic) => topic == TemplateKeys.OrderAmendmentProposed;
}
