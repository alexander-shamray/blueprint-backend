using Notifications.Infrastructure.Delivery;

namespace Notifications.Infrastructure.Sms;

/// <summary>The provider's breaker as the send loop asks after it; never open where none is named.</summary>
internal sealed class SmsBreaker(TimeProvider clock)
{
    public BreakerPark Park { get; } = new(clock);
}
