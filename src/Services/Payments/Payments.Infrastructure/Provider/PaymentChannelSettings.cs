namespace Payments.Infrastructure.Provider;

/// <summary>One channel as configuration gave it, already validated by <c>AddPaymentChannels</c>.</summary>
internal sealed record PaymentChannelSettings(string Name, Uri BaseAddress, string ApiKey);

/// <summary>Every configured channel by name, and the one a new intent takes.</summary>
internal sealed record PaymentChannelsSettings(
    string Default,
    IReadOnlyDictionary<string, PaymentChannelSettings> Channels);
