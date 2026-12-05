using Payments.Application.Provider;

namespace Payments.Application.Tests;

/// <summary>Channels that hand out one provider under any name, and remember which names were asked for.</summary>
internal sealed class OneChannel(IPaymentProvider provider, string @default = "default") : IPaymentChannels
{
    public List<string> Asked { get; } = [];

    public string Default => @default;

    public bool Holds(string channel) => true;

    public IPaymentProvider For(string channel)
    {
        Asked.Add(channel);
        return provider;
    }

    public ProviderNotification ReadNotification(
        string channel,
        ProviderNotificationRequest request,
        DateTimeOffset now) =>
        For(channel).ReadNotification(request, now);
}
