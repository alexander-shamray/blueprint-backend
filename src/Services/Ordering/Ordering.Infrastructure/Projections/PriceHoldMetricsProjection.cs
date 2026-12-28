using System.Globalization;
using Common.Application;
using Ordering.Application.Orders;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;

namespace Ordering.Infrastructure.Projections;

/// <summary>§13.3's counters of a held price, by how the hold ended or went on.</summary>
/// <remarks>As in <see cref="AmendmentMetricsProjection"/>, only the claim that inserts a fact's row counts it.
/// </remarks>
public sealed class PriceHoldMetricsProjection(IDbConnectionFactory connections, OrderMetrics metrics)
    : IProjectionHandler<OrderConfirmedDomainEvent>,
      IProjectionHandler<OrderPriceHoldExtendedDomainEvent>,
      IProjectionHandler<OrderRepricedDomainEvent>,
      IProjectionHandler<OrderPriceProposalClosedDomainEvent>,
      IProjectionHandler<OrderCancelledDomainEvent>
{
    public Task HandleAsync(OrderConfirmedDomainEvent domainEvent, CancellationToken ct) =>
        domainEvent.PriceHeld
            ? CountAsync(domainEvent.OrderId, "hold-paid", OrderMetrics.HoldPaid, ct)
            : Task.CompletedTask;

    public Task HandleAsync(OrderPriceHoldExtendedDomainEvent domainEvent, CancellationToken ct)
    {
        string until = domainEvent.PriceHeldUntil.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

        return CountAsync(domainEvent.OrderId, $"hold-extended/{until}", OrderMetrics.HoldExtended, ct);
    }

    /// <summary>Only a price nobody was asked about; an accepted one is counted as its proposal closes.</summary>
    public Task HandleAsync(OrderRepricedDomainEvent domainEvent, CancellationToken ct)
    {
        string attempt = domainEvent.Attempt.ToString(CultureInfo.InvariantCulture);

        return domainEvent.ProposalId is null
            ? CountAsync(domainEvent.OrderId, $"hold-lowered/{attempt}", OrderMetrics.HoldLowered, ct)
            : Task.CompletedTask;
    }

    public async Task HandleAsync(OrderPriceProposalClosedDomainEvent domainEvent, CancellationToken ct)
    {
        string? outcome = domainEvent.Outcome switch
        {
            ProposalState.Accepted => OrderMetrics.HoldAccepted,
            ProposalState.Declined => OrderMetrics.HoldDeclined,
            ProposalState.Expired => OrderMetrics.HoldUnanswered,
            // The order was cancelled with the question open, which says nothing of the price.
            _ => null
        };

        if (outcome is null
            || !await CountAsync(domainEvent.OrderId, $"hold-answer/{domainEvent.ProposalId.Value}", outcome, ct))
            return;

        if (outcome != OrderMetrics.HoldUnanswered && domainEvent.ProposedAt is { } proposedAt)
            metrics.PriceAnswered(domainEvent.OccurredAt - proposedAt);
    }

    public Task HandleAsync(OrderCancelledDomainEvent domainEvent, CancellationToken ct) =>
        domainEvent is { PriceHeld: true, Reason: CancellationReason.PaymentTimeout }
            ? CountAsync(domainEvent.OrderId, "hold-limit", OrderMetrics.HoldLimitReached, ct)
            : Task.CompletedTask;

    private async Task<bool> CountAsync(OrderId order, string fact, string outcome, CancellationToken ct)
    {
        if (!await CountedFacts.ClaimAsync(connections, order, fact, ct))
            return false;

        metrics.PriceHoldEnded(outcome);
        return true;
    }
}
