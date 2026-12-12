using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.ExpireProposal;

/// <summary>Closes a proposal nobody answered; <see cref="Order.ExpireProposal"/> owns the rule (ADR-335).</summary>
public sealed class ExpireProposalHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<ExpireProposalCommand, Result>
{
    public async Task<Result> HandleAsync(ExpireProposalCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        order.ExpireProposal(new ProposalId(command.ProposalId), clock.GetUtcNow());

        return Result.Success();
    }
}
