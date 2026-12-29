namespace Payments.Application.Provider;

/// <summary>A configured channel, as a client choosing one is told of it.</summary>
/// <param name="OnDelivery">Whether the money is collected on delivery, so nothing is held before it (ADR-271).</param>
public sealed record PaymentChannel(string Name, bool OnDelivery);

/// <summary>The providers this host can reach, each a named registration of the port (ADR-234).</summary>
public interface IPaymentChannels
{
    /// <summary>The channel an intent is opened on where its order names none.</summary>
    string Default { get; }

    /// <summary>Every channel configured, in ordinal order of name.</summary>
    IReadOnlyList<PaymentChannel> Configured { get; }

    /// <summary>Whether a channel of that name is configured, without building its adapter.</summary>
    bool Holds(string channel);

    /// <exception cref="UnknownPaymentChannelException">No channel of that name is configured.</exception>
    IPaymentProvider For(string channel);

    /// <summary>Reads a notification by the named channel's scheme; a name that is no channel is refused.</summary>
    /// <exception cref="NotificationRejectedException">Any refusal, an unknown name's included (ADR-241).</exception>
    ProviderNotification ReadNotification(string channel, ProviderNotificationRequest request, DateTimeOffset now);
}
