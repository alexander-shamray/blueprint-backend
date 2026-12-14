using Common.Domain;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Domain.Common;

namespace Ordering.Infrastructure;

/// <summary>Refuses at start a tax table no order could be priced by, naming the key (ADR-053, ADR-337).</summary>
internal sealed class OrderingJurisdictionValidator : IValidateOptions<OrderingJurisdictionOptions>
{
    private const string Section =
        $"{OrderingJurisdictionOptions.SectionName}:{nameof(OrderingJurisdictionOptions.Tax)}";

    public ValidateOptionsResult Validate(string? name, OrderingJurisdictionOptions options)
    {
        List<string> failures = [];
        foreach (var (category, rate) in options.Tax.Rates)
        {
            try
            {
                TaxRate.Of(category, rate);
            }
            catch (DomainException e)
            {
                failures.Add($"{Section}:{nameof(TaxOptions.Rates)}:{category}: {e.Message}");
            }
        }

        // A table with no default would leave an uncategorised product untaxed without a word.
        if (options.Tax.DefaultCategory is { } standard
                ? !options.Tax.Rates.ContainsKey(standard)
                : options.Tax.Rates.Count > 0)
        {
            failures.Add(
                $"{Section}:{nameof(TaxOptions.DefaultCategory)} must name one of " +
                $"{Section}:{nameof(TaxOptions.Rates)}'s categories.");
        }

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
