using Microsoft.Extensions.Configuration;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.PriceHold;

/// <summary>How long a price is held, as configuration says it; off unless it says otherwise.</summary>
public sealed class PriceHoldOptions
{
    public const string SectionName = "Ordering:PriceHold";

    /// <summary>Set while the operator's file is there, so that its removal is not read as its rules.</summary>
    public const string FileReadKey = SectionName + ":FileRead";

    public bool Enabled { get; set; }

    public TimeSpan DefaultWindow { get; set; } = PriceHoldRules.Off.DefaultWindow;

    public IReadOnlyList<PriceHoldRuleOptions> Rules { get; set; } = [];

    public TimeSpan ConsentTimeout { get; set; } = PriceHoldRules.Off.ConsentTimeout;

    public TimeSpan OverallLimit { get; set; } = PriceHoldRules.Off.OverallLimit;

    /// <summary>Throws on a value of the wrong kind, a rule's included.</summary>
    internal static PriceHoldOptions Bind(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection(SectionName);
        PriceHoldOptions options = section.Get<PriceHoldOptions>() ?? new PriceHoldOptions();
        IConfigurationSection rules = section.GetSection(nameof(Rules));
        if (!string.IsNullOrEmpty(rules.Value))
            throw new InvalidOperationException($"{rules.Path} is a list of rules, and holds '{rules.Value}'.");

        // One by one, since the binder leaves out of a list an item it cannot bind.
        options.Rules =
        [
            .. rules.GetChildren().Select(rule => rule.Get<PriceHoldRuleOptions>() ?? new PriceHoldRuleOptions())
        ];
        return options;
    }

    /// <summary>Of options <see cref="PriceHoldOptionsValidator"/> finds nothing wrong with.</summary>
    internal PriceHoldRules ToRules() => new(
        Enabled,
        DefaultWindow,
        [
            .. Rules.Select(rule =>
                new PriceHoldRule(rule.Currency!, rule.Measure!.Value, rule.From, rule.Below, rule.Window!.Value))
        ],
        ConsentTimeout,
        OverallLimit);
}

/// <summary>One <see cref="PriceHoldRule"/>, each member null where it was left out.</summary>
public sealed class PriceHoldRuleOptions
{
    public string? Currency { get; set; }

    public PriceMeasure? Measure { get; set; }

    public decimal? From { get; set; }

    public decimal? Below { get; set; }

    public TimeSpan? Window { get; set; }
}
