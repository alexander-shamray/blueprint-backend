namespace Notifications.Application.Preferences;

/// <summary>The pairs no preference switches off: a jurisdiction's (ADR-120) and an always-sent topic's.</summary>
/// <param name="pairs">
/// <c>NotificationsJurisdictionOptions.Required</c>, once start-up has refused any pair outside the service class
/// (ADR-120).
/// </param>
public sealed class RequiredPairs(IEnumerable<ConsentPair> pairs)
{
    private readonly HashSet<ConsentPair> _pairs = [.. pairs];

    public bool Contains(ConsentPair pair) => ConsentVocabulary.IsAlwaysSent(pair.Topic) || _pairs.Contains(pair);
}
