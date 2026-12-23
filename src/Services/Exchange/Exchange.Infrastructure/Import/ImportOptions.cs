using Common.Infrastructure.Validation;
using Exchange.Domain.Flows;

namespace Exchange.Infrastructure.Import;

/// <summary>How often each flow is read, and when everything is (ADR-368).</summary>
public sealed class ImportOptions
{
    /// <summary>The configuration section, named once (§15.4).</summary>
    public const string SectionName = "Exchange:Import";

    public const string MinimumInterval = "00:00:10";

    public const string MaximumInterval = "1.00:00:00";

    [TimeSpanRange(MinimumInterval, MaximumInterval)]
    public TimeSpan ProductsInterval { get; init; } = TimeSpan.FromMinutes(5);

    [TimeSpanRange(MinimumInterval, MaximumInterval)]
    public TimeSpan PricesInterval { get; init; } = TimeSpan.FromMinutes(5);

    [TimeSpanRange(MinimumInterval, MaximumInterval)]
    public TimeSpan StockInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>When each day, in UTC, everything is read again.</summary>
    public TimeOnly FullAt { get; init; } = new(1, 0);

    /// <summary>An outage longer than this is followed by a read of everything.</summary>
    [TimeSpanRange(MinimumInterval, MaximumInterval)]
    public TimeSpan FullAfterOutage { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How long after its last read a flow is reported: twice its interval, and no sooner than ten minutes, so
    /// that one failed page is not yet news.</summary>
    public TimeSpan StaleAfter(FlowKind kind)
    {
        TimeSpan soonest = TimeSpan.FromMinutes(10);
        TimeSpan twice = PaceOf(kind).Interval * 2;

        return twice > soonest ? twice : soonest;
    }

    public FlowPace PaceOf(FlowKind kind) =>
        new(
            kind switch
            {
                FlowKind.Products => ProductsInterval,
                FlowKind.Prices => PricesInterval,
                _ => StockInterval
            },
            FullAt,
            FullAfterOutage);
}
