using Payments.Application.Provider;

namespace Payments.Infrastructure.Provider;

/// <summary>Resolves a channel's adapter over its own named client, if it dials anyone (ADR-234).</summary>
internal sealed class PaymentChannels(
    IHttpClientFactory clients,
    ProviderMetrics metrics,
    PaymentChannelsSettings settings)
    : IPaymentChannels
{
    public string Default => settings.Default;

    public IReadOnlyList<PaymentChannel> Offered { get; } =
    [
        .. settings.Channels
            .Where(channel => channel.Value.Offered)
            .OrderBy(channel => channel.Key, StringComparer.Ordinal)
            .Select(channel => new PaymentChannel(channel.Key, channel.Value.BaseAddress is null))
    ];

    public bool Offers(string channel) => settings.Channels.GetValueOrDefault(channel) is { Offered: true };

    public bool Holds(string channel) => settings.Channels.ContainsKey(channel);

    public IPaymentProvider For(string channel) =>
        settings.Channels.GetValueOrDefault(channel) switch
        {
            null => throw new UnknownPaymentChannelException(channel),
            { BaseAddress: null } found => new OnDeliveryProvider(found),
            { } found =>
                new HttpPaymentProvider(clients.CreateClient(DependencyInjection.ClientName(channel)), metrics, found)
        };

    public ProviderNotification ReadNotification(
        string channel,
        ProviderNotificationRequest request,
        DateTimeOffset now)
    {
        // ADR-245: verified under no secret, which always refuses, after the work a channel's own refusal costs.
        if (!Holds(channel))
            NotificationSignature.Verify(request, [], now);

        return For(channel).ReadNotification(request, now);
    }
}
