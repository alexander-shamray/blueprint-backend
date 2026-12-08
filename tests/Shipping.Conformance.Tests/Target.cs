using System.Globalization;

namespace Shipping.Conformance.Tests;

/// <summary>The carrier under test and everything a check needs beside it.</summary>
public sealed class Target(CarrierClient carrier, Profile profile, TimeSpan wait, TimeSpan pause, Action<string> say)
{
    public CarrierClient Carrier { get; } = carrier;

    public Profile Profile { get; } = profile;

    /// <summary>How long an event is waited for before its absence is a failure.</summary>
    public TimeSpan Wait { get; } = wait;

    /// <summary>Between two reads of one booking while an event is waited for.</summary>
    public TimeSpan Pause { get; } = pause;

    /// <summary>The address that selects <paramref name="scenario"/>; null, and said, where it is excused.</summary>
    public Address? Address(string scenario)
    {
        if (Profile.Address(scenario) is { } address)
            return address;

        Excused(scenario);
        return null;
    }

    /// <summary>Whether the profile excuses <paramref name="name"/>, saying the reason where it does.</summary>
    public bool Excused(string name)
    {
        if (!Profile.Excused.TryGetValue(name, out string? reason))
            return false;

        say($"excused, {name}: {reason}");
        return true;
    }
}

/// <summary>What the suite is given, from the environment (the README beside this file owns the table).</summary>
public sealed record ConformanceSettings(Uri? BaseAddress, string ApiKey, string ProfilePath, TimeSpan Wait)
{
    public const string BaseAddressKey = "CONFORMANCE_BASE_ADDRESS";
    public const string ApiKeyKey = "CONFORMANCE_API_KEY";
    public const string ProfileKey = "CONFORMANCE_PROFILE";
    public const string WaitKey = "CONFORMANCE_WAIT_SECONDS";

    // §14.1's local-development default, the value deploy/compose/services/shipping.yml gives Shipping.
    private const string LocalApiKey = "local-dev-carrier";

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

        string wait = Value(environment, WaitKey) ?? "30";
        if (!int.TryParse(wait, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ||
            seconds is < 1 or > 3600)
        {
            throw new ConformanceException($"{WaitKey} is a number of seconds from 1 to 3600.");
        }

        return new ConformanceSettings(
            address,
            Value(environment, ApiKeyKey) ?? (address is null ? LocalApiKey : throw Missing(ApiKeyKey)),
            Value(environment, ProfileKey) ?? (address is null ? SimulatorProfile : throw Missing(ProfileKey)),
            TimeSpan.FromSeconds(seconds));
    }

    private static ConformanceException Missing(string key) =>
        new($"{key} is not set, and a carrier at an address brings no default for it.");

    private static string? Value(Func<string, string?> environment, string key) =>
        environment(key) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
