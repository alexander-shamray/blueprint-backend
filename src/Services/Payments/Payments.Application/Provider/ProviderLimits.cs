using Common.Contracts.Payments.V1;

namespace Payments.Application.Provider;

/// <summary>What a verdict may carry and still be recorded; the reference's width is the published one.</summary>
public static class ProviderLimits
{
    public const int MaxReasonLength = 100;

    /// <summary>A channel's configured name, which an intent keeps and a route later carries.</summary>
    public const int MaxChannelNameLength = PaymentLimits.MaxChannelNameLength;

    /// <summary>A URL or a code's payload; what a provider sends beyond it is not an action a client can use.</summary>
    public const int MaxActionPayloadLength = 2048;
}
