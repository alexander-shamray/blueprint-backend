using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Notifications.Conformance.Tests;

/// <summary>
/// What a provider's holder tells the suite about its sandbox (ADR-270, ADR-259): the number that selects each
/// scenario, and each check the provider is excused from with the reason, which every run prints.
/// </summary>
public sealed partial class Profile
{
    public const string Accepted = "accepted";
    public const string Refused = "refused";

    public const string RefusesKey = "refusesKey";
    public const string RemembersId = "remembersId";
    public const string KnowsItsMessages = "knowsItsMessages";

    /// <summary>Every scenario a number selects; a profile names each or excuses it.</summary>
    public static readonly IReadOnlyList<string> Scenarios = [Accepted, Refused];

    /// <summary>The rules no number selects, which a profile may excuse and nothing else does.</summary>
    public static readonly IReadOnlyList<string> Rules = [RefusesKey, RemembersId, KnowsItsMessages];

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly Dictionary<string, string> _numbers;

    private Profile(Dictionary<string, string> numbers, IReadOnlyDictionary<string, string> excused)
    {
        _numbers = numbers;
        Excused = excused;
    }

    private sealed record Scenario(string? Number = null, string? Excused = null);

    private sealed record Written(Dictionary<string, Scenario> Scenarios, Dictionary<string, string>? Excused = null);

    public IReadOnlyDictionary<string, string> Excused { get; }

    /// <summary>The number that selects <paramref name="scenario"/>, or null where the profile excuses it.</summary>
    public string? Number(string scenario) => _numbers.GetValueOrDefault(scenario);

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

    /// <summary>Refuses a name it does not know and a scenario neither given a number nor excused.</summary>
    /// <remarks>ADR-259: a misspelt excuse would otherwise excuse nothing and say nothing.</remarks>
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

        Dictionary<string, string> numbers = [];
        Dictionary<string, string> excused = written.Excused ?? [];
        foreach (string name in Scenarios)
        {
            switch (written.Scenarios.GetValueOrDefault(name))
            {
                case { Number: { } number, Excused: null }:
                    if (!Recipient().IsMatch(number))
                        throw new ConformanceException($"The profile's number for {name} is not one in E.164.");

                    numbers[name] = number;
                    break;
                case { Number: null, Excused: { } reason }:
                    excused[name] = reason;
                    break;
                default:
                    throw new ConformanceException(
                        $"The profile neither gives {name} a number nor excuses it with a reason, or does both.");
            }
        }

        // The serialiser holds a member's nullability and not a dictionary value's, so a null reason reaches here.
        if (excused.FirstOrDefault(excuse => string.IsNullOrWhiteSpace(excuse.Value)).Key is { } unsaid)
            throw new ConformanceException($"The profile excuses {unsaid} without saying why.");

        return new Profile(numbers, excused);
    }

    [GeneratedRegex(Figures.NumberPattern)]
    private static partial Regex Recipient();
}

/// <summary>A rule of the protocol the provider broke, or an input the suite cannot run on.</summary>
public sealed class ConformanceException(string message) : Exception(message);
