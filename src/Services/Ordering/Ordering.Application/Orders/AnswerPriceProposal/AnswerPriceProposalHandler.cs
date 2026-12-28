using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.AnswerPriceProposal;

/// <summary>Takes the answer from the order's own customer and from nobody else (ADR-420).</summary>
public sealed class AnswerPriceProposalHandler(IOrderRepository orders, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<AnswerPriceProposalCommand, Result>
{
    public async Task<Result> HandleAsync(AnswerPriceProposalCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);

        // No "orders:admin" here either: staff may cancel for a customer, never consent.
        if (order is null || !currentUser.TryGetId(out Guid caller) || order.CustomerId.Value != caller)
            return Result.Failure(OrderErrors.NotFound);

        var id = new ProposalId(command.ProposalId);
        if (order.PriceProposals.All(p => p.Id != id))
            return Result.Failure(OrderErrors.ProposalNotFound);

        try
        {
            if (command.Accept)
                order.AcceptPrice(id, clock.GetUtcNow());
            else
                order.DeclinePrice(id, clock.GetUtcNow());
        }
        catch (DomainException)
        {
            return Result.Failure(OrderErrors.ProposalClosed);
        }

        return Result.Success();
    }
}
