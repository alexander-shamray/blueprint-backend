namespace Payments.Infrastructure.Provider;

/// <summary>One channel as configuration gave it, already validated by <c>AddPaymentChannels</c>.</summary>
/// <remarks>
/// ADR-234: the secret authenticates what the provider sends back, and without one the channel accepts no
/// notification. The three after it are what a start tells the provider beside the money, each optional. ADR-236:
/// the previous secret is accepted beside the current one, so a rotation refuses nothing.
/// </remarks>
internal sealed record PaymentChannelSettings(
    string Name,
    Uri BaseAddress,
    string ApiKey,
    string? NotificationSecret = null,
    string? ReturnUrl = null,
    string? Description = null,
    string? Locale = null,
    string? NotificationSecretPrevious = null)
{
    /// <summary>Every secret a notification may be signed with; none, and the channel accepts nothing.</summary>
    public IReadOnlyList<string> NotificationSecrets { get; } =
        [.. new[] { NotificationSecret, NotificationSecretPrevious }.OfType<string>().Where(s => s.Length > 0)];

    // Without this the generated one would print both secrets.
    public override string ToString() => $"{nameof(PaymentChannelSettings)} {{ Name = {Name} }}";
}

/// <summary>Every configured channel by name, and the one a new intent takes.</summary>
internal sealed record PaymentChannelsSettings(
    string Default,
    IReadOnlyDictionary<string, PaymentChannelSettings> Channels);
