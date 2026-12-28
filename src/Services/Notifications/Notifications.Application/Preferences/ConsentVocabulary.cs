using Notifications.Application.Rendering;

namespace Notifications.Application.Preferences;

/// <summary>ADR-120's closed key: the topics the preferences read lists and the channels each is sent on.</summary>
/// <remarks>
/// A service topic is one order event, and any other class is a new ADR before it is a value here (ADR-053 rule 4);
/// the class is what decides a pair's default.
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
        TemplateKeys.OrderPriceProposed,
        TemplateKeys.OrderPriceLowered,
        TemplateKeys.OrderPacked,
        TemplateKeys.OrderCancelled,
        TemplateKeys.PaymentDeclined,
        TemplateKeys.PaymentRefunded,
        TemplateKeys.ShipmentDispatched,
        TemplateKeys.ShipmentDelivered,
        TemplateKeys.ReceiptIssued
    ];

    /// <summary>The reminders a customer asks for, off until they do (ADR-364).</summary>
    public static readonly IReadOnlyList<string> ReminderTopics = [TemplateKeys.RunningOut];

    /// <summary>Every topic, in the order the preferences read lists them.</summary>
    public static readonly IReadOnlyList<string> Topics = [.. ServiceTopics, .. ReminderTopics];

    public static bool IsTopic(string? topic) => topic is not null && Topics.Contains(topic);

    public static bool IsChannel(string? channel) => channel is not null && Channels.Contains(channel);

    /// <summary>A service topic defaults on, on every channel; any other class defaults off, always.</summary>
    public static bool IsService(string topic) => ServiceTopics.Contains(topic);

    /// <summary>A topic no preference switches off, in any deployment.</summary>
    /// <remarks>One that asks for an answer (ADR-336), or that says an unpaid order's price moved (ADR-419).</remarks>
    public static bool IsAlwaysSent(string topic) =>
        topic is TemplateKeys.OrderAmendmentProposed
            or TemplateKeys.OrderPriceProposed
            or TemplateKeys.OrderPriceLowered;
}
