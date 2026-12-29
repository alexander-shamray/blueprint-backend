using Common.Application;

namespace Payments.Application.Channels.GetPaymentChannels;

public sealed record GetPaymentChannelsQuery : IQuery<IReadOnlyList<PaymentChannelView>>;
