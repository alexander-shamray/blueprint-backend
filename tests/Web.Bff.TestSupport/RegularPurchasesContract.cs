// Removed with: Ordering
using System.Globalization;
using Ordering.Purchases.V1;

namespace Web.Bff.TestSupport;

/// <summary>What <c>Web.Bff</c> needs of Ordering's regular purchases RPC (ADR-023).</summary>
/// <remarks>The BFF asks as the customer, so each expectation is of that customer's own profile (ADR-365).</remarks>
public static class RegularPurchasesContract
{
    public const string Consumer = "Web.Bff";

    public const string Provider = "Ordering.Api";

    private static readonly ContractPurchase Milk = new("milk", "Milk", 1.5m, BoughtDaysAgo: 9, RunsOutInDays: 1);

    private static readonly ContractPurchase Unnamed = new("unnamed", null, 2m, BoughtDaysAgo: 1, RunsOutInDays: 40);

    /// <summary>Every expectation of the provider, each verified on both sides (ADR-045).</summary>
    public static IReadOnlyList<RegularPurchasesInteraction> Interactions { get; } =
    [
        new RegularPurchasesInteraction(
            "a customer's regular purchases come back, the soonest to run out first",
            SwitchedOff: false,
            [Unnamed, Milk],
            [("milk", "running_out"), ("unnamed", "stocked")]),

        // Nothing bought regularly and a profile switched off are different facts to tell a customer.
        new RegularPurchasesInteraction(
            "a customer with no regular purchases has an empty profile that is recorded",
            SwitchedOff: false,
            [],
            []),
        new RegularPurchasesInteraction(
            "a customer who switched the profile off is told so and shown nothing",
            SwitchedOff: true,
            [],
            [])
    ];

    /// <summary>The interactions' descriptions, a serialisable datum for both suites' theories.</summary>
    public static IEnumerable<string> Descriptions => Interactions.Select(i => i.Description);

    public static RegularPurchasesInteraction Named(string description) =>
        Interactions.SingleOrDefault(i => i.Description == description) ??
        throw new RegularPurchasesContractException($"No interaction is described as '{description}'.");

    /// <summary>Throws unless <paramref name="reply"/> is within the consumer's own tolerance (§12.6).</summary>
    public static void Verify(
        RegularPurchasesInteraction interaction,
        IReadOnlyDictionary<string, Guid> published,
        GetRegularPurchasesReply reply)
    {
        Require(interaction, reply.Recorded != interaction.SwitchedOff, $"recorded came back {reply.Recorded}");
        Require(interaction, reply.Purchase.Count == interaction.Then.Count, $"{reply.Purchase.Count} came back");

        foreach ((RegularPurchase purchase, (string alias, string supply)) in reply.Purchase.Zip(interaction.Then))
        {
            ContractPurchase given = interaction.Given.Single(g => g.Alias == alias);

            // Canonical D-form, as the proto states: stricter than the tool's own parse on purpose.
            Require(
                interaction,
                Guid.TryParseExact(purchase.ProductId, "D", out Guid product) && product == published[alias],
                $"'{purchase.ProductId}' came back where {alias} belongs");
            Require(interaction, purchase.HasProductName == given.Name is not null, $"{alias}'s name is wrong");
            Require(interaction, given.Name is null || purchase.ProductName == given.Name, $"{alias}'s name is wrong");
            Require(interaction, purchase.Supply == supply, $"{alias} came back {purchase.Supply}");
            Require(interaction, Decimal(purchase.LastQuantity) == given.Quantity, $"{alias}'s quantity is wrong");
            Require(interaction, Decimal(purchase.IntervalDays) > 0m, $"{alias} has no interval");
            Require(interaction, purchase.Unit.Length > 0, $"{alias} has no unit");
            Require(
                interaction,
                purchase.LastBoughtAt is { } bought && purchase.RunsOutAt is { } ends && bought.Seconds < ends.Seconds,
                $"{alias}'s dates are missing or crossed");
        }
    }

    private static decimal? Decimal(string text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            ? value
            : null;

    private static void Require(RegularPurchasesInteraction interaction, bool holds, string otherwise)
    {
        if (!holds)
            throw new RegularPurchasesContractException($"'{interaction.Description}': {otherwise}.");
    }
}

/// <summary>One expectation of the provider, whose description names the test on both sides of the hop.</summary>
/// <param name="Then">Exactly the entries the provider answers, in order, each alias with its supply.</param>
public sealed record RegularPurchasesInteraction(
    string Description,
    bool SwitchedOff,
    IReadOnlyList<ContractPurchase> Given,
    IReadOnlyList<(string Alias, string Supply)> Then);

/// <summary>A row of the customer's profile when an interaction runs, bought on three days up to the last.</summary>
public sealed record ContractPurchase(
    string Alias,
    string? Name,
    decimal Quantity,
    int BoughtDaysAgo,
    int RunsOutInDays);

/// <summary>A reply the contract forbids, as a type both sides can throw without Shouldly.</summary>
public sealed class RegularPurchasesContractException : Exception
{
    public RegularPurchasesContractException()
    {
    }

    public RegularPurchasesContractException(string message)
        : base(message)
    {
    }

    public RegularPurchasesContractException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
