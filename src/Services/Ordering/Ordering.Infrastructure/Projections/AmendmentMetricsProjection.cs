using System.Data;
using System.Globalization;
using Common.Application;
using Dapper;
using Ordering.Application.Orders;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;

namespace Ordering.Infrastructure.Projections;

/// <summary>§13.3's counters of what packing changes: each event claims its row, and only the claim that inserts it
/// counts.</summary>
/// <remarks>Rows of its own and not flags on the summary, since an order has any number of each (ADR-379).</remarks>
public sealed class AmendmentMetricsProjection(IDbConnectionFactory connections, OrderMetrics metrics)
    : IProjectionHandler<OrderAmendedDomainEvent>,
      IProjectionHandler<OrderAmendmentProposedDomainEvent>,
      IProjectionHandler<OrderAmendmentAcceptedDomainEvent>,
      IProjectionHandler<OrderAmendmentClosedDomainEvent>,
      IProjectionHandler<PackingClaimLapsedDomainEvent>
{
    private const string ClaimSql =
        """
        INSERT INTO ordering.OrderCountedFacts (OrderId, Fact)
        SELECT @OrderId, @Fact
        WHERE NOT EXISTS (
            SELECT 1
            FROM ordering.OrderCountedFacts WITH (UPDLOCK, HOLDLOCK)
            WHERE OrderId = @OrderId
                AND Fact = @Fact);
        """;

    public async Task HandleAsync(OrderAmendedDomainEvent domainEvent, CancellationToken ct)
    {
        string revision = domainEvent.Revision.ToString(CultureInfo.InvariantCulture);
        if (!await ClaimAsync(domainEvent.OrderId, $"amended/{revision}", ct))
            return;

        metrics.Amended(OrderMetrics.Applied);
        if (domainEvent.OrderedTotal is { } ordered)
            metrics.AmendedTotal(domainEvent.Total, ordered);

        // The acceptance only asked for the payment, so this is where such a proposal ends.
        if (domainEvent.SupplementSequence is not null)
            metrics.ProposalEnded(ProposalStates.Accepted, supplemented: true);
    }

    public async Task HandleAsync(OrderAmendmentProposedDomainEvent domainEvent, CancellationToken ct)
    {
        if (await ClaimAsync(domainEvent.OrderId, $"proposed/{domainEvent.ProposalId.Value}", ct))
            metrics.Amended(OrderMetrics.Proposed);
    }

    public async Task HandleAsync(OrderAmendmentAcceptedDomainEvent domainEvent, CancellationToken ct)
    {
        if (!await ClaimAsync(domainEvent.OrderId, $"accepted/{domainEvent.ProposalId.Value}", ct))
            return;

        if (domainEvent.ProposedAt is { } proposedAt)
            metrics.Consented(domainEvent.OccurredAt - proposedAt);
        if (domainEvent.Supplement is null)
            metrics.ProposalEnded(ProposalStates.Accepted, supplemented: false);
    }

    public async Task HandleAsync(OrderAmendmentClosedDomainEvent domainEvent, CancellationToken ct)
    {
        if (!await ClaimAsync(domainEvent.OrderId, $"closed/{domainEvent.ProposalId.Value}", ct))
            return;

        metrics.ProposalEnded(
            ProposalStates.ToCode(domainEvent.Outcome),
            supplemented: domainEvent.SupplementSequence is not null);
    }

    public async Task HandleAsync(PackingClaimLapsedDomainEvent domainEvent, CancellationToken ct)
    {
        string claimedAt = domainEvent.ClaimedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        if (await ClaimAsync(domainEvent.OrderId, $"lapsed/{claimedAt}", ct))
            metrics.ClaimLapsed();
    }

    private async Task<bool> ClaimAsync(OrderId order, string fact, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return await connection.ExecuteAsync(
            new CommandDefinition(ClaimSql, new { OrderId = order.Value, Fact = fact }, cancellationToken: ct)) > 0;
    }
}
