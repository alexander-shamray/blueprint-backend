using System.Diagnostics.Metrics;
using Ordering.Domain.Common;

namespace Ordering.Application.Orders;

/// <summary>§13.3's business instruments, recorded by projections after commit, never by a handler.</summary>
/// <remarks>Not in Common.Application, because <c>Placed</c> takes a domain <see cref="Money"/> (§13.3).</remarks>
public sealed class OrderMetrics
{
    /// <summary>The product names no tax category (ADR-340).</summary>
    public const string Uncategorised = "uncategorised";

    /// <summary>The product names a tax category the deployment's table has no rate for (ADR-340).</summary>
    public const string Unrated = "unrated";

    /// <summary>An amendment the order took, one its customer accepted and a line put back included.</summary>
    public const string Applied = "applied";

    /// <summary>An amendment put to the customer (ADR-335).</summary>
    public const string Proposed = "proposed";

    /// <summary>A payment confirmed on an order whose price was held to a time.</summary>
    public const string HoldPaid = "paid";

    /// <summary>The prices were still the current ones at the hold's end, so it went on.</summary>
    public const string HoldExtended = "extended";

    /// <summary>The order took the current prices with nobody asked, since it costs no more at them.</summary>
    public const string HoldLowered = "lowered";

    /// <summary>The customer agreed to a higher price.</summary>
    public const string HoldAccepted = "accepted";

    /// <summary>The customer refused a higher price.</summary>
    public const string HoldDeclined = "declined";

    /// <summary>The customer gave no answer about a higher price.</summary>
    public const string HoldUnanswered = "unanswered";

    /// <summary>The order ended unpaid.</summary>
    public const string HoldLimitReached = "limit_reached";

    /// <summary>Around one, where most amendments of a weighed order fall.</summary>
    private static readonly InstrumentAdvice<double> RatioBuckets = new()
    {
        HistogramBucketBoundaries = [0.25, 0.5, 0.75, 0.9, 0.95, 0.99, 1, 1.01, 1.05, 1.1, 1.25, 1.5, 2]
    };

    /// <summary>Up to the hour, past any time an adopter would give a customer to answer in.</summary>
    private static readonly InstrumentAdvice<double> ConsentBuckets = new()
    {
        HistogramBucketBoundaries = [5, 10, 20, 30, 60, 120, 180, 240, 300, 600, 1200, 1800, 3600]
    };

    private readonly Counter<long> _placed;
    private readonly Counter<long> _cancelled;
    private readonly Histogram<double> _value;
    private readonly Histogram<double> _fulfilmentSeconds;
    private readonly Counter<long> _linesTaxedByDefault;
    private readonly Counter<long> _amendments;
    private readonly Histogram<double> _amendedRatio;
    private readonly Counter<long> _proposals;
    private readonly Histogram<double> _consentSeconds;
    private readonly Counter<long> _supplements;
    private readonly Counter<long> _claimsLapsed;
    private readonly Counter<long> _priceHolds;
    private readonly Histogram<double> _priceAnswerSeconds;

    public OrderMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create("Ordering.Orders");

        _placed = meter.CreateCounter<long>(
            "orders.placed",
            unit: "{order}",
            description: "Orders successfully placed.");
        _cancelled = meter.CreateCounter<long>("orders.cancelled", unit: "{order}");
        _value = meter.CreateHistogram<double>(
            "orders.value",
            description: "The order total, in the currency its tag names.");
        _fulfilmentSeconds = meter.CreateHistogram<double>(
            "orders.fulfilment.duration",
            unit: "s",
            description: "Placed to confirmed.");
        _linesTaxedByDefault = meter.CreateCounter<long>(
            "orders.lines.taxed_by_default",
            unit: "{line}",
            description: "Lines placed at the default tax category, by why their product's own was not used.");
        _amendments = meter.CreateCounter<long>(
            "orders.amendments",
            unit: "{amendment}",
            description: "Amendments applied, a line put back included, or put to the customer.");
        _amendedRatio = meter.CreateHistogram<double>(
            "orders.amended.ratio",
            unit: "1",
            description: "An amended order's total over its total at the quantities it was placed with.",
            tags: null,
            advice: RatioBuckets);
        _proposals = meter.CreateCounter<long>(
            "orders.proposals",
            unit: "{proposal}",
            description: "Proposals that ended, by how.");
        _consentSeconds = meter.CreateHistogram<double>(
            "orders.proposals.consent.duration",
            unit: "s",
            description: "Proposed to accepted by the customer.",
            tags: null,
            advice: ConsentBuckets);
        _supplements = meter.CreateCounter<long>(
            "orders.supplements",
            unit: "{payment}",
            description: "Supplementary payments that ended, by how their proposal did.");
        _claimsLapsed = meter.CreateCounter<long>(
            "orders.packing.claims_lapsed",
            unit: "{claim}",
            description: "Packing claims found lapsed as the order was taken again.");
        _priceHolds = meter.CreateCounter<long>(
            "orders.price_holds",
            unit: "{hold}",
            description: "Holds of an unpaid order's price that ended or went on, by how.");
        _priceAnswerSeconds = meter.CreateHistogram<double>(
            "orders.price_answer.duration",
            unit: "s",
            description: "A higher price put to the customer, to their yes or no.",
            tags: null,
            advice: ConsentBuckets);
    }

    public void Placed(Money total)
    {
        _placed.Add(1, new KeyValuePair<string, object?>("currency", total.Currency));
        _value.Record((double)total.Amount, new KeyValuePair<string, object?>("currency", total.Currency));
    }

    /// <summary>Tagged with a <c>CancellationReasons</c> code, a bounded set, never an id (§13.3).</summary>
    public void Cancelled(string reason) =>
        _cancelled.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void Fulfilled(TimeSpan placedToConfirmed) =>
        _fulfilmentSeconds.Record(placedToConfirmed.TotalSeconds);

    /// <param name="reason"><see cref="Uncategorised"/> or <see cref="Unrated"/>, never a category (§13.3).</param>
    public void LinesTaxedByDefault(int lines, string reason) =>
        _linesTaxedByDefault.Add(lines, new KeyValuePair<string, object?>("reason", reason));

    /// <param name="outcome"><see cref="Applied"/> or <see cref="Proposed"/>.</param>
    public void Amended(string outcome) =>
        _amendments.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>No ratio of an order placed at nothing.</summary>
    public void AmendedTotal(Money amended, Money ordered)
    {
        if (ordered.Amount > 0)
            _amendedRatio.Record((double)(amended.Amount / ordered.Amount));
    }

    public void Consented(TimeSpan proposedToAccepted) =>
        _consentSeconds.Record(proposedToAccepted.TotalSeconds);

    /// <param name="outcome">A final <see cref="ProposalStates"/> code.</param>
    /// <param name="supplemented">Whether it had asked for a payment, which ended the same way (ADR-379).</param>
    public void ProposalEnded(string outcome, bool supplemented)
    {
        _proposals.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        if (supplemented)
            _supplements.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
    }

    public void ClaimLapsed() => _claimsLapsed.Add(1);

    /// <param name="outcome">One of the <c>Hold</c> codes above.</param>
    public void PriceHoldEnded(string outcome) =>
        _priceHolds.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    public void PriceAnswered(TimeSpan proposedToAnswered) =>
        _priceAnswerSeconds.Record(proposedToAnswered.TotalSeconds);
}
