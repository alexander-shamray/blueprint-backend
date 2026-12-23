using Common.Application;
using MassTransit;
using Ordering.Application.Orders.ExpireProposal;

namespace Ordering.Infrastructure.Messaging;

/// <summary>Hands a proposal's timer to <see cref="ExpireProposalHandler"/> (ADR-335).</summary>
/// <remarks>Not a <c>CommandConsumer</c>, which takes the commands §3.2's row says this service accepts.</remarks>
public sealed class ProposalExpiredConsumer(IDispatcher dispatcher) : IConsumer<ProposalExpired>
{
    public Task Consume(ConsumeContext<ProposalExpired> context) =>
        dispatcher.SendAsync(
            new ExpireProposalCommand(
                context.Message.OrderId,
                context.Message.ProposalId,
                context.Message.SupplementSequence),
            context.CancellationToken);
}
