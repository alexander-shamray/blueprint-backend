using Common.Application;

namespace Ordering.Application.Orders.AnswerPriceProposal;

/// <summary>The customer's answer to a new price on an order they have not paid for.</summary>
/// <remarks>As <see cref="AnswerProposal.AnswerProposalCommand"/>: no customer, and not <c>IIdempotentCommand</c>.</remarks>
public sealed record AnswerPriceProposalCommand(Guid OrderId, Guid ProposalId, bool Accept) : ICommand<Result>;
