using System.Text.Json;

namespace Payments.Conformance.Tests;

/// <summary>
/// What a channel's holder tells the suite about its sandbox (ADR-259): the amount that selects each scenario,
/// and each check the channel is excused from with the reason, which every run prints.
/// </summary>
public sealed class Profile
{
    public const string Authorised = "authorised";
    public const string Declined = "declined";
    public const string Captured = "captured";
    public const string ActionApproved = "actionApproved";
    public const string ActionDeclined = "actionDeclined";
    public const string ActionUnanswered = "actionUnanswered";
    public const string RefundSucceeded = "refundSucceeded";
    public const string RefundFailed = "refundFailed";

    public const string KeyReuse = "keyReuse";
    public const string ReadFollowsWrites = "readFollowsWrites";
    public const string FindByKey = "findByKey";
    public const string RefusedRedelivery = "refusedRedelivery";
    public const string UnansweredRedelivery = "unansweredRedelivery";

    /// <summary>Every scenario an amount selects; a profile names each or excuses it.</summary>
    public static readonly IReadOnlyList<string> Scenarios =
    [
        Authorised,
        Declined,
        Captured,
        ActionApproved,
        ActionDeclined,
        ActionUnanswered,
        RefundSucceeded,
        RefundFailed
    ];

    /// <summary>The checks no amount selects, which a profile may excuse and nothing else does.</summary>
    public static readonly IReadOnlyList<string> Rules =
    [
        KeyReuse,
        ReadFollowsWrites,
        FindByKey,
        RefusedRedelivery,
        UnansweredRedelivery
    ];

    private readonly Dictionary<string, long> _amounts;

    private Profile(
        string currency,
        string? unknownReference,
        Dictionary<string, long> amounts,
        IReadOnlyDictionary<string, string> excused)
    {
        Currency = currency;
        UnknownReference = unknownReference;
        _amounts = amounts;
        Excused = excused;
    }

    public string Currency { get; }

    /// <summary>A reference the channel holds no payment under; with none the suite makes one up.</summary>
    public string? UnknownReference { get; }

    public IReadOnlyDictionary<string, string> Excused { get; }

    /// <summary>The amount that selects <paramref name="scenario"/>, or null where the profile excuses it.</summary>
    public long? Amount(string scenario) => _amounts.TryGetValue(scenario, out long amount) ? amount : null;

    public static Profile Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ConformanceException($"The profile at {path} cannot be read: {e.Message}");
        }
    }

    /// <summary>Refuses a name it does not know and a scenario neither given an amount nor excused.</summary>
    /// <remarks>ADR-259: a misspelt excuse would otherwise excuse nothing and say nothing.</remarks>
    public static Profile Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("currency", out JsonElement currency)
            || currency.ValueKind != JsonValueKind.String
            || currency.GetString() is not { Length: 3 } code
            || !code.All(char.IsAsciiLetterUpper))
        {
            throw new ConformanceException("A profile is an object whose currency is three capital letters.");
        }

        foreach (JsonProperty member in root.EnumerateObject())
        {
            if (!Members.Contains(member.Name))
                throw new ConformanceException($"A profile holds {member.Name}, which is no member of one.");
        }

        Dictionary<string, string> excused = [];
        if (root.TryGetProperty("excused", out JsonElement excuses))
        {
            if (excuses.ValueKind != JsonValueKind.Object)
                throw new ConformanceException("A profile's excused is an object of rules and their reasons.");

            foreach (JsonProperty excuse in excuses.EnumerateObject())
            {
                if (!Rules.Contains(excuse.Name))
                    throw new ConformanceException($"A profile excuses {excuse.Name}, which is no rule of the suite.");

                excused[excuse.Name] = Reason(excuse.Name, excuse.Value);
            }
        }

        Dictionary<string, long> amounts = [];
        if (root.TryGetProperty("scenarios", out JsonElement scenarios))
        {
            if (scenarios.ValueKind != JsonValueKind.Object)
                throw new ConformanceException("A profile's scenarios is an object of scenarios by name.");

            foreach (JsonProperty scenario in scenarios.EnumerateObject())
            {
                if (!Scenarios.Contains(scenario.Name))
                    throw new ConformanceException($"A profile names {scenario.Name}, which is no scenario.");

                bool stated = scenario.Value.ValueKind == JsonValueKind.Object;
                if (stated
                    && scenario.Value.TryGetProperty("amountMinor", out JsonElement amount)
                    && amount.TryGetInt64(out long minor)
                    && minor >= 0)
                {
                    amounts[scenario.Name] = minor;
                }
                else if (stated && scenario.Value.TryGetProperty("excused", out JsonElement reason))
                {
                    excused[scenario.Name] = Reason(scenario.Name, reason);
                }
                else
                {
                    throw new ConformanceException(
                        $"The profile's {scenario.Name} holds neither an amountMinor nor an excused reason.");
                }
            }
        }

        foreach (string scenario in Scenarios)
        {
            if (!amounts.ContainsKey(scenario) && !excused.ContainsKey(scenario))
            {
                throw new ConformanceException(
                    $"The profile neither gives {scenario} an amount nor excuses it with a reason.");
            }
        }

        string? unknown = null;
        if (root.TryGetProperty("unknownReference", out JsonElement reference))
        {
            unknown = reference.ValueKind == JsonValueKind.String && reference.GetString() is { Length: > 0 } given
                ? given
                : throw new ConformanceException("A profile's unknownReference is a reference, as text.");
        }

        return new Profile(code, unknown, amounts, excused);
    }

    private static readonly string[] Members = ["currency", "unknownReference", "scenarios", "excused"];

    private static string Reason(string name, JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { } reason && !string.IsNullOrWhiteSpace(reason)
            ? reason
            : throw new ConformanceException($"The profile excuses {name} without saying why.");
}

/// <summary>A rule of the protocol the channel broke, or an input the suite cannot run on.</summary>
public sealed class ConformanceException(string message) : Exception(message);
