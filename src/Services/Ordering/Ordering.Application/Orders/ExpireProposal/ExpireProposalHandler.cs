using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.ExpireProposal;

/// <summary>Closes a proposal nobody answered, or nobody paid for; <see cref="Order"/> owns both rules (ADR-335,
/// ADR-379).</summary>
public sealed class ExpireProposalHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<ExpireProposalCommand, Result>
{
    public async Task<Result> HandleAsync(ExpireProposalCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        if (command.SupplementSequence is { } sequence)
            order.CloseUnpaid(sequence, clock.GetUtcNow());
        else
            order.ExpireProposal(new ProposalId(command.ProposalId), clock.GetUtcNow());

        return Result.Success();
    }
}
