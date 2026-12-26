using Common.Application;
using Common.Infrastructure.Outbox;
using MassTransit;
using Ordering.Domain.Orders.Events;

namespace Ordering.Infrastructure.Messaging;

/// <summary>Arms a proposal's timer once the proposal has committed, on ADR-021's scheduler (ADR-335).</summary>
/// <remarks>Off the outbox's <c>Local</c> lane, so a send that fails is retried as any row is (§9.4). A second timer,
/// from a row delivered twice, finds the proposal closed.</remarks>
public sealed class ProposalTimer(IMessageScheduler scheduler, TimeProvider clock)
    : IProjectionHandler<OrderAmendmentProposedDomainEvent>
{
    public Task HandleAsync(OrderAmendmentProposedDomainEvent domainEvent, CancellationToken ct) =>
        BrokerDeadline.SendAsync(
            token => scheduler.ScheduleSend(
                Endpoints.ProposalTimersQueue,
                domainEvent.ExpiresAt.UtcDateTime,
                new ProposalExpired(domainEvent.OrderId.Value, domainEvent.ProposalId.Value),
                token),
            clock,
            ct);
}
