using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Common.Application;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§13.3's counters of what packing changes, each fact counted once however often its row is delivered
/// (ADR-379).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderAmendmentMetricsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private static readonly OrderId Order = new(Guid.Parse("77777777-0000-0000-0000-000000000001"));

    private static readonly ProposalId Proposal = new(Guid.Parse("77777777-0000-0000-0000-000000000002"));

    private readonly ConcurrentQueue<(string Instrument, double Value, string? Tag)> _recorded = new();

    private readonly MeterListener _listener = new();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();

        // The host's own factory, since a meter name is process-wide and ProposalTimerTests' host runs beside this one.
        IMeterFactory factory = fixture.Factory.Services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Ordering.Orders" && ReferenceEquals(instrument.Meter.Scope, factory))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
        _listener.Start();
    }

    public ValueTask DisposeAsync()
    {
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task An_amendment_counts_once_a_revision_beside_what_it_came_to_against_what_was_ordered()
    {
        await ProjectAsync(Amended(1, 8m), Amended(1, 8m));
        await ProjectAsync(Amended(2, 12m), Amended(1, 8m));

        Recorded("orders.amendments").ShouldBe([(1d, "applied"), (1d, "applied")]);
        Recorded("orders.amended.ratio").ShouldBe([(0.8d, null), (1.2d, null)]);
        Recorded("orders.proposals").ShouldBeEmpty("neither was put to the customer");
    }

    [Fact]
    public async Task One_older_than_the_ordered_total_and_one_of_an_order_placed_at_nothing_have_no_ratio()
    {
        await ProjectAsync(
            Amended(1, 8m) with { OrderedTotal = null },
            Amended(2, 8m) with { OrderedTotal = Money.Zero("EUR") });

        Recorded("orders.amendments").Length.ShouldBe(2);
        Recorded("orders.amended.ratio").ShouldBeEmpty();
    }

    [Fact]
    public async Task A_proposal_counts_as_it_is_put_and_as_it_ends_with_the_time_its_yes_took()
    {
        OrderAmendmentAcceptedDomainEvent accepted = new(
            Order,
            Proposal,
            Money.Of(8m, "EUR"),
            At.AddSeconds(90),
            ProposedAt: At);

        await ProjectAsync(Proposed(), Proposed(), accepted, accepted);

        Recorded("orders.amendments").ShouldBe([(1d, "proposed")]);
        Recorded("orders.proposals").ShouldBe([(1d, "accepted")]);
        Recorded("orders.proposals.consent.duration").ShouldBe([(90d, null)]);
        Recorded("orders.supplements").ShouldBeEmpty();
    }

    [Fact]
    public async Task One_that_waits_for_its_payment_has_ended_only_once_that_has()
    {
        await ProjectAsync(
            new OrderAmendmentAcceptedDomainEvent(
                Order,
                Proposal,
                Money.Of(12m, "EUR"),
                At.AddSeconds(30),
                new Supplement(1, Money.Of(2m, "EUR"), At.AddMinutes(5)),
                At));
        Recorded("orders.proposals.consent.duration").ShouldBe([(30d, null)]);
        Recorded("orders.proposals").ShouldBeEmpty();

        await ProjectAsync(Amended(1, 12m) with { SupplementSequence = 1 });
        Recorded("orders.proposals").ShouldBe([(1d, "accepted")]);
        Recorded("orders.supplements").ShouldBe([(1d, "accepted")]);
    }

    [Fact]
    public async Task One_that_ends_otherwise_is_counted_by_how_and_its_supplement_with_it()
    {
        OrderAmendmentClosedDomainEvent unpaid = new(Order, Proposal, ProposalState.Unpaid, At, 1);
        OrderAmendmentClosedDomainEvent declined = new(
            Order,
            new ProposalId(Guid.CreateVersion7()),
            ProposalState.Declined,
            At);

        await ProjectAsync(unpaid, unpaid, declined);

        Recorded("orders.proposals").ShouldBe([(1d, "unpaid"), (1d, "declined")], ignoreOrder: true);
        Recorded("orders.supplements").ShouldBe([(1d, "unpaid")]);
    }

    [Fact]
    public async Task A_lapsed_claim_counts_once_and_the_next_one_of_the_order_again()
    {
        PackingClaimLapsedDomainEvent lapsed = new(Order, At, At.AddMinutes(31));

        await ProjectAsync(lapsed, lapsed, lapsed with { ClaimedAt = At.AddMinutes(31) });

        Recorded("orders.packing.claims_lapsed").Length.ShouldBe(2);
    }

    [Fact]
    public async Task Another_hosts_amendment_is_not_this_ones()
    {
        await using ServiceProvider other = new ServiceCollection()
            .AddMetrics()
            .AddSingleton<OrderMetrics>()
            .BuildServiceProvider();

        other.GetRequiredService<OrderMetrics>().Amended(OrderMetrics.Proposed);
        await ProjectAsync(Amended(1, 8m));

        Recorded("orders.amendments").ShouldBe([(1d, "applied")]);
    }

    private static OrderAmendedDomainEvent Amended(int revision, decimal total) =>
        new(Order, revision, Money.Of(total, "EUR"), [], At, OrderedTotal: Money.Of(10m, "EUR"));

    private static OrderAmendmentProposedDomainEvent Proposed() =>
        new(Order, Proposal, Money.Of(8m, "EUR"), Money.Of(10m, "EUR"), [], At.AddMinutes(5), At);

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        _recorded.Enqueue((instrument.Name, value, tags.IsEmpty ? null : tags[0].Value?.ToString()));

    private (double Value, string? Tag)[] Recorded(string instrument) =>
        [.. _recorded.Where(r => r.Instrument == instrument).Select(r => (r.Value, r.Tag))];

    private async Task ProjectAsync(params object[] events)
    {
        await fixture.StageOutboxAsync(
        [
            .. events.Select(e =>
                OutboxMessage.Stage(e, OutboxLane.Local, Order.Value, fixture.MessageTypes, fixture.OutboxJson))
        ]);

        await fixture.ProcessOutboxBatchAsync();
    }
}
