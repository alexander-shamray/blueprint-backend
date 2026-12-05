using Payments.Application.Provider;

namespace Payments.Infrastructure.Provider;

/// <summary>Resolves a channel's adapter over its own named client, and so its own pipeline (ADR-234).</summary>
internal sealed class PaymentChannels(
    IHttpClientFactory clients,
    ProviderMetrics metrics,
    PaymentChannelsSettings settings)
    : IPaymentChannels
{
    public string Default => settings.Default;

    public bool Holds(string channel) => settings.Channels.ContainsKey(channel);

    public IPaymentProvider For(string channel) =>
        settings.Channels.TryGetValue(channel, out PaymentChannelSettings? found)
            ? new HttpPaymentProvider(clients.CreateClient(DependencyInjection.ClientName(channel)), metrics, found)
            : throw new UnknownPaymentChannelException(channel);
}
