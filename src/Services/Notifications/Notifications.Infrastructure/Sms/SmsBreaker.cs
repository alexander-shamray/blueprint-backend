using Notifications.Application.Preferences;
using Notifications.Infrastructure.Delivery;

namespace Notifications.Infrastructure.Sms;

/// <summary>Each provider's breaker as the send loop asks after it; never open where none is named.</summary>
internal sealed class SmsBreaker(TimeProvider clock)
{
    public BreakerPark Park { get; } = new(clock);

    /// <summary>The second provider's, which parks only the texts handed to it (ADR-295).</summary>
    public BreakerPark Fallback { get; } = new(clock);

    /// <summary>The lanes the claims park texts by whose breaker is open, each told with when its break ends.</summary>
    /// <remarks>The first provider's texts are the channel's lane, the second's its client's name (ADR-295).</remarks>
    public IReadOnlyList<string> Parked(Action<string, DateTimeOffset?> told)
    {
        List<string> lanes = [];

        (string Lane, BreakerPark Park)[] breakers =
            [(ConsentVocabulary.Sms, Park), (SmsHop.FallbackClientName, Fallback)];

        foreach ((string lane, BreakerPark park) in breakers)
        {
            if (park.IsOpen)
            {
                lanes.Add(lane);
                told(lane, park.ParkedUntil);
            }
        }

        return lanes;
    }
}
