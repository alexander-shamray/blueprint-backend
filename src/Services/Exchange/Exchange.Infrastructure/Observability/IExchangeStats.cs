namespace Exchange.Infrastructure.Observability;

/// <summary>What <see cref="ExchangeMetrics"/>' gauges ask of the tables.</summary>
public interface IExchangeStats
{
    /// <summary>Flows whose last read ended longer ago than <c>ImportOptions.StaleAfter</c> allows, by flow.</summary>
    IReadOnlyList<Counted> StaleFlows();

    /// <summary>Records an owner refused and has not accepted since, by flow.</summary>
    IReadOnlyList<Counted> OpenRefusals();

    /// <summary>What the source should have been told of by now, by what waits: an order, a document or a status.
    /// </summary>
    IReadOnlyList<Counted> OverdueSales();

    /// <summary>Documents, or statuses of them, a person has to resend or close.</summary>
    int RefusedDocuments();
}

/// <param name="What">The value of the measurement's one tag.</param>
/// <param name="Found">How many there are, zero included.</param>
public sealed record Counted(string What, int Found);
