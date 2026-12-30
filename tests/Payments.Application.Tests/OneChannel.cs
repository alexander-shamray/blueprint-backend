using Payments.Application.Provider;

namespace Payments.Application.Tests;

/// <summary>Channels that hand out one provider under any name but <paramref name="missing"/>, offer all of those but
/// <paramref name="withdrawn"/>, and remember which names were asked for.</summary>
internal sealed class OneChannel(
    IPaymentProvider provider,
    string @default = "default",
    string? missing = null,
    string? withdrawn = null)
    : IPaymentChannels
{
    public List<string> Asked { get; } = [];

    public string Default => @default;

    public IReadOnlyList<PaymentChannel> Offered => [new(@default, OnDelivery: false)];

    public bool Offers(string channel) => Holds(channel) && channel != withdrawn;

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
