namespace Payments.Application.Provider;

/// <summary>The providers this host can reach, each a named registration of the port (ADR-234).</summary>
public interface IPaymentChannels
{
    /// <summary>The channel a new intent is opened on.</summary>
    string Default { get; }

    /// <summary>Whether a channel of that name is configured, without building its adapter.</summary>
    bool Holds(string channel);

    /// <exception cref="UnknownPaymentChannelException">No channel of that name is configured.</exception>
    IPaymentProvider For(string channel);

    /// <summary>Reads a notification by the named channel's scheme; a name that is no channel is refused alike.</summary>
    /// <exception cref="NotificationRejectedException">Any refusal, an unknown name's included (ADR-241).</exception>
    ProviderNotification ReadNotification(string channel, ProviderNotificationRequest request, DateTimeOffset now);
}
