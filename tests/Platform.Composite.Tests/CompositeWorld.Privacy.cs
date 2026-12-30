using Privacy.TestSupport;

namespace Platform.Composite.Tests;

/// <summary>What Privacy reads that no Compose unit gives it here.</summary>
public sealed partial class CompositeWorld
{
    static partial void AddPrivacy(List<(string Host, string Key, string Value)> settings) =>
        settings.AddRange(
            PrivacyApiFactory.PrivacySettings.Select(setting => ("privacy-api", setting.Key, setting.Value!)));
}
