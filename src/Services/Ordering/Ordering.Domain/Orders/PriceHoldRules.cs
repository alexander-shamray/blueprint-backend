namespace Ordering.Domain.Orders;

/// <summary>What a rule judges: each line's unit price, or what the order costs.</summary>
public enum PriceMeasure
{
    UnitPrice,
    OrderTotal
}

/// <summary>How long a price in one band is held.</summary>
/// <param name="From">The band's lowest amount, which is in it; null for no lowest.</param>
/// <param name="Below">The amount the band stops short of; null for no highest.</param>
public sealed record PriceHoldRule(
    string Currency,
    PriceMeasure Measure,
    decimal? From,
    decimal? Below,
    TimeSpan Window)
{
    internal bool Matches(string currency, decimal amount) =>
        string.Equals(Currency, currency, StringComparison.Ordinal)
        && (From is null || amount >= From)
        && (Below is null || amount < Below);
}

/// <summary>How long an order's prices are held, as an operator says.</summary>
/// <param name="DefaultWindow">For a line no rule matches.</param>
/// <param name="ConsentTimeout">How long the customer has to answer a new price.</param>
/// <param name="OverallLimit">From placing the order to the latest a hold or a proposal may run to.</param>
public sealed record PriceHoldRules(
    bool Enabled,
    TimeSpan DefaultWindow,
    IReadOnlyList<PriceHoldRule> Rules,
    TimeSpan ConsentTimeout,
    TimeSpan OverallLimit)
{
    /// <summary>The least time a customer is given to pay, so no window is shorter.</summary>
    public static readonly TimeSpan MinimumWindow = TimeSpan.FromMinutes(10);

    /// <summary>What holds where an operator has said nothing.</summary>
    public static PriceHoldRules Off { get; } = new(
        false,
        TimeSpan.FromMinutes(15),
        [],
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(60));

    /// <summary>The shortest of the lines' windows and of those the total matches, so one expensive item shortens the
    /// whole order.</summary>
    public TimeSpan WindowFor(string currency, IEnumerable<decimal> unitPrices, decimal total) =>
        unitPrices
            .Select(price => Matching(PriceMeasure.UnitPrice, currency, price).DefaultIfEmpty(DefaultWindow).Min())
            .Concat(Matching(PriceMeasure.OrderTotal, currency, total))
            .Min();

    private IEnumerable<TimeSpan> Matching(PriceMeasure measure, string currency, decimal amount) =>
        Rules.Where(rule => rule.Measure == measure && rule.Matches(currency, amount)).Select(rule => rule.Window);
}
