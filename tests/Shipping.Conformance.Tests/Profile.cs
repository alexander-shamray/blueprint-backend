using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shipping.Conformance.Tests;

/// <summary>Where a booking goes, as the document's <c>Address</c> has it.</summary>
public sealed record Address(string Line1, string City, string PostalCode, string Country, string? Line2 = null);

/// <summary>
/// What a carrier's holder tells the suite about its sandbox (ADR-275): the address that selects each scenario,
/// and each check the carrier is excused from with the reason, which every run prints.
/// </summary>
public sealed class Profile
{
    public const string Booked = "booked";
    public const string Refused = "refused";
    public const string Delivered = "delivered";
    public const string TooLate = "tooLate";

    public const string OwnReference = "ownReference";
    public const string UnknownReferenceRule = "unknownReference";
    public const string RefusesKey = "refusesKey";

    /// <summary>Every scenario an address selects; a profile names each or excuses it.</summary>
    public static readonly IReadOnlyList<string> Scenarios = [Booked, Refused, Delivered, TooLate];

    /// <summary>The rules no address selects, which a profile may excuse and nothing else does.</summary>
    public static readonly IReadOnlyList<string> Rules = [OwnReference, UnknownReferenceRule, RefusesKey];

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly Dictionary<string, Address> _addresses;

    private Profile(
        string? unknownReference,
        Dictionary<string, Address> addresses,
        IReadOnlyDictionary<string, string> excused)
    {
        UnknownReference = unknownReference;
        _addresses = addresses;
        Excused = excused;
    }

    private sealed record Scenario(Address? Address = null, string? Excused = null);

    private sealed record Written(
        Dictionary<string, Scenario> Scenarios,
        Dictionary<string, string>? Excused = null,
        string? UnknownReference = null);

    /// <summary>A reference the carrier holds no booking under; with none the suite makes one up.</summary>
    public string? UnknownReference { get; }

    public IReadOnlyDictionary<string, string> Excused { get; }

    /// <summary>The address that selects <paramref name="scenario"/>, or null where the profile excuses it.</summary>
    public Address? Address(string scenario) => _addresses.GetValueOrDefault(scenario);

    public static Profile Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ConformanceException($"The profile at {path} cannot be read: {e.Message}");
        }
    }

    /// <summary>Refuses a name it does not know and a scenario neither given an address nor excused.</summary>
    /// <remarks>ADR-275: a misspelt excuse would otherwise excuse nothing and say nothing.</remarks>
    public static Profile Parse(string json)
    {
        Written written;
        try
        {
            written = JsonSerializer.Deserialize<Written>(json, Strict)
                ?? throw new ConformanceException("A profile is an object.");
        }
        catch (JsonException e)
        {
            throw new ConformanceException($"The profile is not one: {e.Message}");
        }

        if (written.Scenarios.Keys.Except(Scenarios).FirstOrDefault() is { } noScenario)
            throw new ConformanceException($"A profile names {noScenario}, which is no scenario.");
        if (written.Excused?.Keys.Except(Rules).FirstOrDefault() is { } noRule)
            throw new ConformanceException($"A profile excuses {noRule}, which is no rule of the suite.");
        if (written.UnknownReference is { } given && string.IsNullOrWhiteSpace(given))
            throw new ConformanceException("A profile's unknownReference is a reference.");

        Dictionary<string, Address> addresses = [];
        Dictionary<string, string> excused = written.Excused ?? [];
        foreach (string name in Scenarios)
        {
            switch (written.Scenarios.GetValueOrDefault(name))
            {
                case { Address: { } address, Excused: null }:
                    addresses[name] = address;
                    break;
                case { Address: null, Excused: { } reason }:
                    excused[name] = reason;
                    break;
                default:
                    throw new ConformanceException(
                        $"The profile neither gives {name} an address nor excuses it with a reason, or does both.");
            }
        }

        // The serialiser holds a member's nullability and not a dictionary value's, so a null reason reaches here.
        if (excused.FirstOrDefault(excuse => string.IsNullOrWhiteSpace(excuse.Value)).Key is { } unsaid)
            throw new ConformanceException($"The profile excuses {unsaid} without saying why.");

        return new Profile(written.UnknownReference, addresses, excused);
    }
}

/// <summary>A rule of the protocol the carrier broke, or an input the suite cannot run on.</summary>
public sealed class ConformanceException(string message) : Exception(message);
