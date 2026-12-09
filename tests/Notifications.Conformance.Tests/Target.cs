namespace Notifications.Conformance.Tests;

/// <summary>The provider under test and everything a check needs beside it.</summary>
public sealed class Target(ProviderClient provider, Profile profile, Action<string> say)
{
    public ProviderClient Provider { get; } = provider;

    /// <summary>The number that selects <paramref name="scenario"/>; null, and said, where it is excused.</summary>
    public string? Number(string scenario)
    {
        if (profile.Number(scenario) is { } number)
            return number;

        Excused(scenario);
        return null;
    }

    /// <summary>Whether the profile excuses <paramref name="name"/>, saying the reason where it does.</summary>
    public bool Excused(string name)
    {
        if (!profile.Excused.TryGetValue(name, out string? reason))
            return false;

        say($"excused, {name}: {reason}");
        return true;
    }
}

/// <summary>What the suite is given, from the environment (the README beside this file owns the table).</summary>
public sealed record ConformanceSettings(Uri? BaseAddress, string ApiKey, string ProfilePath)
{
    public const string BaseAddressKey = "CONFORMANCE_BASE_ADDRESS";
    public const string ApiKeyKey = "CONFORMANCE_API_KEY";
    public const string ProfileKey = "CONFORMANCE_PROFILE";

    // §14.1's local-development default, the value deploy/compose/services/notifications.yml gives Notifications.
    private const string LocalApiKey = "local-dev-sms";

    /// <summary>The simulator's profile, beside the binary in a test run and in the image alike.</summary>
    public static string SimulatorProfile => Path.Combine(AppContext.BaseDirectory, "simulator.profile.json");

    /// <summary>With no address the suite is run on the simulator it starts; with one it has no default.</summary>
    public static ConformanceSettings Read(Func<string, string?> environment)
    {
        Uri? address = null;
        if (Value(environment, BaseAddressKey) is { } given &&
            (!Uri.TryCreate(given.TrimEnd('/') + "/", UriKind.Absolute, out address) ||
                (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)))
        {
            throw new ConformanceException($"{BaseAddressKey} must be an absolute http or https address.");
        }

        return new ConformanceSettings(
            address,
            Value(environment, ApiKeyKey) ?? (address is null ? LocalApiKey : throw Missing(ApiKeyKey)),
            Value(environment, ProfileKey) ?? (address is null ? SimulatorProfile : throw Missing(ProfileKey)));
    }

    private static ConformanceException Missing(string key) =>
        new($"{key} is not set, and a provider at an address brings no default for it.");

    private static string? Value(Func<string, string?> environment, string key) =>
        environment(key) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
