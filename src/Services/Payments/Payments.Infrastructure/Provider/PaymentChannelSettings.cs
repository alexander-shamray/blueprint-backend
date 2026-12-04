namespace Payments.Infrastructure.Provider;

/// <summary>One channel as configuration gave it, already validated by <c>AddPaymentChannels</c>.</summary>
/// <remarks>
/// ADR-234: the secret authenticates what the provider sends back, and without one the channel accepts no
/// notification. The last three are what a start tells the provider beside the money, each optional.
/// </remarks>
internal sealed record PaymentChannelSettings(
    string Name,
    Uri BaseAddress,
    string ApiKey,
    string? NotificationSecret = null,
    string? ReturnUrl = null,
    string? Description = null,
    string? Locale = null);

/// <summary>Every configured channel by name, and the one a new intent takes.</summary>
internal sealed record PaymentChannelsSettings(
    string Default,
    IReadOnlyDictionary<string, PaymentChannelSettings> Channels);
