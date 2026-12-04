namespace Payments.Application.Provider;

/// <summary>A recorded intent names a channel this host no longer configures.</summary>
/// <remarks>Terminal (ADR-233): no retry restores the configuration, and another channel is another provider.</remarks>
public sealed class UnknownPaymentChannelException(string channel)
    : Exception($"No payment channel named '{channel}' is configured.")
{
    public string Channel { get; } = channel;
}
