using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.AnswerProposal;

/// <summary>Takes the answer from the order's own customer and from nobody else (ADR-335).</summary>
public sealed class AnswerProposalHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderAmendmentOptions amendment)
    : ICommandHandler<AnswerProposalCommand, Result>
{
    public async Task<Result> HandleAsync(AnswerProposalCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);

        // CancelOrderHandler's 404, without its "orders:admin": staff may cancel for a customer, never consent.
        if (order is null || !currentUser.TryGetId(out Guid caller) || order.CustomerId.Value != caller)
            return Result.Failure(OrderErrors.NotFound);

        var id = new ProposalId(command.ProposalId);
        if (order.Proposals.SingleOrDefault(p => p.Id == id) is not { } proposal)
            return Result.Failure(OrderErrors.ProposalNotFound);

        // An acceptance that still waits for its payment was given all the same (ADR-379).
        bool given = command.Accept
            ? proposal.State is ProposalState.Accepted or ProposalState.AwaitingPayment
            : proposal.State is ProposalState.Declined;
        if (given)
            return Result.Success();

        try
        {
            if (command.Accept)
                order.AcceptProposal(id, clock.GetUtcNow(), amendment.ConsentTimeout);
            else
                order.DeclineProposal(id, clock.GetUtcNow());
        }
        catch (DomainException)
        {
            return Result.Failure(OrderErrors.ProposalClosed);
        }

        return Result.Success();
    }
}
