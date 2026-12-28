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

/// <summary>§13.3's counters of a held price, each fact counted once however often its row is delivered.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderPriceHoldMetricsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private static readonly OrderId Order = new(Guid.Parse("88888888-0000-0000-0000-000000000001"));

    private static readonly OrderId Other = new(Guid.Parse("88888888-0000-0000-0000-000000000003"));

    private static readonly OrderId Another = new(Guid.Parse("88888888-0000-0000-0000-000000000004"));

    private static readonly ProposalId Proposal = new(Guid.Parse("88888888-0000-0000-0000-000000000002"));

    private readonly ConcurrentQueue<(string Instrument, double Value, string? Tag)> _recorded = new();

    private readonly MeterListener _listener = new();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();

        // The host's own factory, since a meter name is process-wide and other collections run hosts beside it.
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
    public async Task A_payment_and_a_lapse_count_once_and_only_where_the_price_was_held()
    {
        await ProjectAsync(Confirmed(held: true), Confirmed(held: true));
        await ProjectAsync(Confirmed(held: false) with { OrderId = Other });
        Holds().ShouldBe(["paid"]);

        OrderCancelledDomainEvent lapsed = Cancelled(CancellationReason.PaymentTimeout);
        await ProjectAsync(lapsed, lapsed);
        await ProjectAsync(
            lapsed with { OrderId = Other, PriceHeld = false },
            Cancelled(CancellationReason.CustomerRequest) with { OrderId = Another });
        Holds().ShouldBe(["paid", "limit_reached"]);
    }

    [Fact]
    public async Task Each_extension_counts_once()
    {
        OrderPriceHoldExtendedDomainEvent first = new(Order, 1, At.AddMinutes(15), At);
        OrderPriceHoldExtendedDomainEvent second = first with { PriceHeldUntil = At.AddMinutes(30) };

        await ProjectAsync(first, first, second, first);

        Holds().ShouldBe(["extended", "extended"]);
    }

    [Theory]
    [InlineData(ProposalState.Accepted, "accepted", 90d)]
    [InlineData(ProposalState.Declined, "declined", 90d)]
    [InlineData(ProposalState.Expired, "unanswered", null)]
    [InlineData(ProposalState.Cancelled, null, null)]
    public async Task A_question_counts_by_its_answer_with_the_time_one_took(
        ProposalState state,
        string? outcome,
        double? seconds)
    {
        OrderPriceProposalClosedDomainEvent closed = new(Order, Proposal, state, At.AddSeconds(90), At);

        await ProjectAsync(closed, closed);

        Holds().ShouldBe(outcome is null ? [] : [outcome]);
        Recorded("orders.price_answer.duration").Select(r => r.Value).ShouldBe(seconds is { } took ? [took] : []);
    }

    [Fact]
    public async Task An_answer_older_than_the_time_it_was_asked_at_has_no_duration()
    {
        await ProjectAsync(new OrderPriceProposalClosedDomainEvent(Order, Proposal, ProposalState.Declined, At));

        Holds().ShouldBe(["declined"]);
        Recorded("orders.price_answer.duration").ShouldBeEmpty();
    }

    [Fact]
    public async Task A_price_taken_with_nobody_asked_counts_and_an_accepted_one_does_not_count_twice()
    {
        await ProjectAsync(Repriced(2, null), Repriced(2, null), Repriced(3, Proposal));

        Holds().ShouldBe(["lowered"]);
    }

    private static OrderConfirmedDomainEvent Confirmed(bool held) => new(
        Order,
        new CustomerId(Guid.CreateVersion7()),
        PaymentReference.Of("pay_123"),
        Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
        Money.Of(10m, "EUR"),
        [],
        [],
        At,
        PriceHeld: held);

    private static OrderCancelledDomainEvent Cancelled(CancellationReason reason) => new(
        Order,
        new CustomerId(Guid.CreateVersion7()),
        reason,
        CancellationOrigin.Workflow,
        [],
        At,
        PriceHeld: true);

    private static OrderRepricedDomainEvent Repriced(int attempt, ProposalId? accepted) => new(
        Order,
        attempt,
        Money.Of(8m, "EUR"),
        Money.Of(8m, "EUR"),
        new OrderBreakdown(Money.Of(8m, "EUR"), Money.Zero("EUR"), true),
        [],
        At.AddMinutes(15),
        Money.Of(10m, "EUR"),
        accepted,
        At);

    private string?[] Holds() => [.. Recorded("orders.price_holds").Select(r => r.Tag)];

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
