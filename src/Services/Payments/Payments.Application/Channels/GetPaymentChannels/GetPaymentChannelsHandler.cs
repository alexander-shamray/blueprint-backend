using Common.Application;
using Payments.Application.Provider;

namespace Payments.Application.Channels.GetPaymentChannels;

/// <summary>What this host is configured with, which no table holds and no provider is asked for.</summary>
public sealed class GetPaymentChannelsHandler(IPaymentChannels channels)
    : IQueryHandler<GetPaymentChannelsQuery, IReadOnlyList<PaymentChannelView>>
{
    public Task<IReadOnlyList<PaymentChannelView>> HandleAsync(GetPaymentChannelsQuery query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PaymentChannelView>>(
        [
            .. channels.Configured.Select(channel => new PaymentChannelView(
                channel.Name,
                channel.Name == channels.Default,
                channel.OnDelivery))
        ]);
}
