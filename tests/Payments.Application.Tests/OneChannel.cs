using Payments.Application.Provider;

namespace Payments.Application.Tests;

/// <summary>Channels that hand out one provider under any name but <paramref name="missing"/>, and remember which names
/// were asked for.</summary>
internal sealed class OneChannel(IPaymentProvider provider, string @default = "default", string? missing = null)
    : IPaymentChannels
{
    public List<string> Asked { get; } = [];

    public string Default => @default;

    public IReadOnlyList<PaymentChannel> Configured => [new(@default, OnDelivery: false)];

    public bool Holds(string channel) => channel != missing;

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
