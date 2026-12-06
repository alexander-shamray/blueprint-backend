namespace Payments.Conformance.Tests;

/// <summary>The channel under test and everything a check needs beside it.</summary>
public sealed class Target(
    ChannelClient channel,
    NotificationListener listener,
    IProviderDriver driver,
    Profile profile,
    TimeSpan wait,
    Action<string> say)
{
    public ChannelClient Channel { get; } = channel;

    public NotificationListener Listener { get; } = listener;

    public IProviderDriver Driver { get; } = driver;

    public Profile Profile { get; } = profile;

    /// <summary>How long a notification is waited for before its absence is a failure.</summary>
    public TimeSpan Wait { get; } = wait;

    /// <summary>The amount that selects <paramref name="scenario"/>; null, and said, where it is excused.</summary>
    public long? Amount(string scenario)
    {
        if (Profile.Amount(scenario) is { } amount)
            return amount;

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
public sealed record ConformanceSettings(
    Uri? BaseAddress,
    string ApiKey,
    string Secret,
    string Channel,
    string Listen,
    string Driver,
    string ProfilePath,
    TimeSpan Wait)
{
    public const string BaseAddressKey = "CONFORMANCE_BASE_ADDRESS";
    public const string ApiKeyKey = "CONFORMANCE_API_KEY";
    public const string SecretKey = "CONFORMANCE_NOTIFICATION_SECRET";
    public const string ChannelKey = "CONFORMANCE_CHANNEL";
    public const string ListenKey = "CONFORMANCE_LISTEN";
    public const string DriverKey = "CONFORMANCE_DRIVER";
    public const string ProfileKey = "CONFORMANCE_PROFILE";
    public const string WaitKey = "CONFORMANCE_WAIT_SECONDS";

    public const string SimulatorDriver = "simulator";
    public const string NoDriver = "none";

    /// <summary>The simulator's profile, beside the binary in a test run and in the image alike.</summary>
    public static string SimulatorProfile => Path.Combine(AppContext.BaseDirectory, "simulator.profile.json");

    // §14.1's local-development defaults, the values deploy/compose/services/payments.yml gives Payments.
    private const string LocalApiKey = "local-dev-psp";
    private const string LocalSecret = "local-dev-notification-secret";

    /// <summary>
    /// With no address the suite is run on the simulator it starts; with one, only the simulator's driver
    /// brings defaults, and a channel of anyone else's names its key, secret and profile or the run fails.
    /// </summary>
    public static ConformanceSettings Read(Func<string, string?> environment)
    {
        Uri? address = null;
        if (Value(environment, BaseAddressKey) is { } given)
        {
            if (!Uri.TryCreate(given.TrimEnd('/') + "/", UriKind.Absolute, out address)
                || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
            {
                throw new ConformanceException($"{BaseAddressKey} must be an absolute http or https address.");
            }
        }

        string driver = Value(environment, DriverKey) ?? (address is null ? SimulatorDriver : NoDriver);
        if (driver is not (SimulatorDriver or NoDriver))
            throw new ConformanceException($"{DriverKey} is {SimulatorDriver} or {NoDriver}.");
        if (address is null && driver != SimulatorDriver)
            throw new ConformanceException($"With no {BaseAddressKey} the suite runs its own simulator, driven.");

        bool local = driver == SimulatorDriver;
        string wait = Value(environment, WaitKey) ?? "30";
        if (!int.TryParse(wait, out int seconds) || seconds is < 1 or > 3600)
            throw new ConformanceException($"{WaitKey} is a number of seconds from 1 to 3600.");

        return new ConformanceSettings(
            address,
            Value(environment, ApiKeyKey) ?? (local ? LocalApiKey : throw Missing(ApiKeyKey)),
            Value(environment, SecretKey) ?? (local ? LocalSecret : throw Missing(SecretKey)),
            Value(environment, ChannelKey) ?? "default",
            Value(environment, ListenKey) ?? "http://127.0.0.1:0",
            driver,
            Value(environment, ProfileKey) ?? (local ? SimulatorProfile : throw Missing(ProfileKey)),
            TimeSpan.FromSeconds(seconds));
    }

    private static ConformanceException Missing(string key) =>
        new($"{key} is not set, and only the simulator's driver brings a default for it.");

    private static string? Value(Func<string, string?> environment, string key) =>
        environment(key) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
