using Common.Application;

namespace Ordering.Application.Orders.AnswerPriceProposal;

/// <summary>The customer's answer to a new price on an order they have not paid for.</summary>
/// <remarks>No customer, and not <see cref="IIdempotentCommand"/>, as for an amendment's.</remarks>
public sealed record AnswerPriceProposalCommand(Guid OrderId, Guid ProposalId, bool Accept) : ICommand<Result>;
