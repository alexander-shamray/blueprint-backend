using Common.Application;

namespace Notifications.Application.Preferences.GetPreferences;

/// <summary>Every topic and channel pair of the subject's, as the preferences read shows them (ADR-120).</summary>
/// <remarks>Null for a caller whose subject is not a GUID, who has set none (§11.4).</remarks>
public sealed record GetPreferencesQuery(Guid? SubjectId) : IQuery<IReadOnlyList<PreferenceState>>;
