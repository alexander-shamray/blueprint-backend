using System.Globalization;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;

namespace Ordering.Infrastructure.PriceHold;

/// <summary>What is wrong with the price rules, each naming its key.</summary>
internal static class PriceHoldOptionsValidator
{
    /// <summary>Less is no time to read a message in, let alone answer it.</summary>
    private static readonly TimeSpan ShortestConsent = TimeSpan.FromMinutes(1);

    /// <summary>A deadline further off could not be written as a date, and would fail the checkout.</summary>
    private static readonly TimeSpan Longest =
        TimeSpan.Parse(OrderFulfilmentTimeouts.MaximumDelay, CultureInfo.InvariantCulture);

    /// <param name="stockTimeout">Under the least window even with the hold off, so that turning it on, which no
    /// restart checks, never lets a hold end while the stock is still awaited.</param>
    public static List<string> Failures(PriceHoldOptions options, TimeSpan stockTimeout)
    {
        List<string> failures = [];
        if (stockTimeout >= PriceHoldRules.MinimumWindow)
        {
            failures.Add(
                $"{OrderFulfilmentTimeouts.SectionName}:{nameof(OrderFulfilmentTimeouts.StockTimeoutDelay)} is "
                + $"{stockTimeout}, and must be under {PriceHoldRules.MinimumWindow}, the least time a price is held.");
        }

        Within(failures, nameof(PriceHoldOptions.DefaultWindow), options.DefaultWindow, PriceHoldRules.MinimumWindow);
        for (int i = 0; i < options.Rules.Count; i++)
            Rule(failures, $"{nameof(PriceHoldOptions.Rules)}:{i}", options.Rules[i]);
        Within(failures, nameof(PriceHoldOptions.ConsentTimeout), options.ConsentTimeout, ShortestConsent);
        Within(failures, nameof(PriceHoldOptions.OverallLimit), options.OverallLimit, TimeSpan.Zero);

        // Only of values in their bounds, whose sum cannot overflow.
        if (failures.Count == 0)
        {
            TimeSpan longest = options.Rules.Select(rule => rule.Window!.Value).Append(options.DefaultWindow).Max();
            TimeSpan least = longest + options.ConsentTimeout + PriceHoldRules.MinimumWindow;
            if (options.OverallLimit < least)
            {
                failures.Add(
                    $"{Key(nameof(PriceHoldOptions.OverallLimit))} is {options.OverallLimit}, and must be at least "
                    + $"{least}: the longest window, the time to answer and the least time to pay.");
            }
        }

        return failures;
    }

    private static void Rule(List<string> failures, string at, PriceHoldRuleOptions rule)
    {
        if (rule.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetterUpper))
            failures.Add($"{Key(at)}:{nameof(rule.Currency)} must be three upper-case letters.");
        if (rule.Measure is not { } measure || !Enum.IsDefined(measure))
        {
            failures.Add(
                $"{Key(at)}:{nameof(rule.Measure)} must be one of "
                + $"{string.Join(", ", Enum.GetNames<PriceMeasure>())}.");
        }

        if (rule.From is null && rule.Below is null)
            failures.Add($"{Key(at)} needs {nameof(rule.From)}, {nameof(rule.Below)} or both.");
        if (rule.From < 0)
            failures.Add($"{Key(at)}:{nameof(rule.From)} cannot be negative.");
        if (rule.Below <= (rule.From ?? 0))
            failures.Add($"{Key(at)}:{nameof(rule.Below)} must be above {nameof(rule.From)}, and above zero.");

        if (rule.Window is { } window)
            Within(failures, $"{at}:{nameof(rule.Window)}", window, PriceHoldRules.MinimumWindow);
        else
            failures.Add($"{Key(at)}:{nameof(rule.Window)} is missing.");
    }

    private static void Within(List<string> failures, string member, TimeSpan value, TimeSpan least)
    {
        if (value < least || value > Longest)
            failures.Add($"{Key(member)} is {value}, and must be from {least} to {Longest}.");
    }

    private static string Key(string member) => $"{PriceHoldOptions.SectionName}:{member}";
}
