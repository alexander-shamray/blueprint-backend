using Payments.Application.Provider;

namespace Payments.Infrastructure.Provider;

/// <summary>Resolves a channel's adapter over its own named client, and so its own pipeline (ADR-233).</summary>
internal sealed class PaymentChannels(
    IHttpClientFactory clients,
    ProviderMetrics metrics,
    PaymentChannelsSettings settings)
    : IPaymentChannels
{
    public string Default => settings.Default;

    public IPaymentProvider For(string channel) =>
        settings.Channels.ContainsKey(channel)
            ? new HttpPaymentProvider(clients.CreateClient(DependencyInjection.ClientName(channel)), metrics, channel)
            : throw new UnknownPaymentChannelException(channel);
}
