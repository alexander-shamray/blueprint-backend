using Common.Application;
using Common.Contracts.Payments.V1;
using MassTransit;
using Ordering.Domain.Orders.Events;

namespace Ordering.Infrastructure.Messaging;

/// <summary>Asks Payments for the supplement an acceptance needs, once that has committed (ADR-374).</summary>
/// <remarks>Off the outbox's <c>Local</c> lane, as <see cref="ProposalTimer"/> is. A row delivered twice asks for the
/// same payment again, which Payments answers as the first (ADR-372).</remarks>
public sealed class SupplementRequest(IMessageScheduler scheduler, ISendEndpointProvider sends)
    : IProjectionHandler<OrderAmendmentAcceptedDomainEvent>
{
    public async Task HandleAsync(OrderAmendmentAcceptedDomainEvent domainEvent, CancellationToken ct)
    {
        if (domainEvent.Supplement is not { } supplement)
            return;

        // The timer first, so a payment is never asked for with nothing to end the wait.
        await scheduler.ScheduleSend(
            Endpoints.ProposalTimersQueue,
            supplement.ExpiresAt.UtcDateTime,
            new ProposalExpired(domainEvent.OrderId.Value, domainEvent.ProposalId.Value, supplement.Sequence),
            ct);

        ISendEndpoint payments = await sends.GetSendEndpoint(Endpoints.PaymentsQueue);
        await payments.Send(
            new AuthoriseSupplementaryPayment(
                domainEvent.OrderId.Value,
                supplement.Sequence,
                supplement.Amount.Amount,
                supplement.Amount.Currency),
            ct);
    }
}
