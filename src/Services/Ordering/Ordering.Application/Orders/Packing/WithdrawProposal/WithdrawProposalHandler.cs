using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing.WithdrawProposal;

/// <summary>Any packer holding the claim may, since the one who proposed may have gone (ADR-335).</summary>
public sealed class WithdrawProposalHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : ICommandHandler<WithdrawProposalCommand, Result>
{
    public async Task<Result> HandleAsync(WithdrawProposalCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        var id = new ProposalId(command.ProposalId);
        if (order.Proposals.SingleOrDefault(p => p.Id == id) is not { } proposal)
            return Result.Failure(OrderErrors.ProposalNotFound);

        // Before the claim, as a repeated amendment is: the first may have been the claim's last act.
        if (proposal.State is ProposalState.Withdrawn)
            return Result.Success();

        DateTimeOffset now = clock.GetUtcNow();
        if (PackingClaim.Refuse(order, currentUser, now, fulfilment) is { } refusal)
            return Result.Failure(refusal);

        try
        {
            order.WithdrawProposal(id, now);
        }
        catch (DomainException)
        {
            return Result.Failure(OrderErrors.ProposalClosed);
        }

        return Result.Success();
    }
}
