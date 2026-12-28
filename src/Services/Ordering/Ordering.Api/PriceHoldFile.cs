using Common.Web;
using Ordering.Infrastructure.PriceHold;

namespace Ordering.Api;

/// <summary>The file an operator changes how long a price is held in, with no restart.</summary>
/// <remarks>Here and not in Infrastructure, which does not reference <see cref="SwitchFile"/>'s assembly.</remarks>
public static class PriceHoldFile
{
    /// <summary>Where the file is; a host that sets none reads none.</summary>
    public const string PathKey = PriceHoldOptions.SectionName + ":File";

    private const string RulesKey = PriceHoldOptions.SectionName + ":" + nameof(PriceHoldOptions.Rules);

    private static readonly string[] Keys =
    [
        PriceHoldOptions.SectionName + ":" + nameof(PriceHoldOptions.Enabled),
        PriceHoldOptions.SectionName + ":" + nameof(PriceHoldOptions.DefaultWindow),
        PriceHoldOptions.SectionName + ":" + nameof(PriceHoldOptions.ConsentTimeout),
        PriceHoldOptions.SectionName + ":" + nameof(PriceHoldOptions.OverallLimit),
        RulesKey
    ];

    /// <summary>Layered after what is already read, so the file wins.</summary>
    public static IConfigurationBuilder AddPriceHoldFile(this ConfigurationManager configuration)
    {
        // File or no file: two sources' lists merge item by item into rules nobody wrote.
        if (configuration.GetSection(RulesKey).Exists())
        {
            throw new InvalidOperationException(
                $"{RulesKey} may be set only in the file {PathKey} names, and another source sets it.");
        }

        return configuration[PathKey] is { Length: > 0 } path
            ? configuration.AddSwitchFile(path, Admits, readKey: PriceHoldOptions.FileReadKey)
            : configuration;
    }

    /// <summary>These alone, so the file changes no other setting (ADR-187).</summary>
    private static bool Admits(string key) =>
        Keys.Contains(key, StringComparer.OrdinalIgnoreCase)
        || key.StartsWith(RulesKey + ConfigurationPath.KeyDelimiter, StringComparison.OrdinalIgnoreCase);
}
