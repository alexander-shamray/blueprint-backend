namespace Payments.Application.Provider;

/// <summary>A recorded intent names a channel this host no longer configures.</summary>
/// <remarks>Terminal: no retry restores the configuration, and another channel reaches another provider.</remarks>
public sealed class UnknownPaymentChannelException(string channel)
    : Exception($"No payment channel named '{channel}' is configured.")
{
    public string Channel { get; } = channel;
}
