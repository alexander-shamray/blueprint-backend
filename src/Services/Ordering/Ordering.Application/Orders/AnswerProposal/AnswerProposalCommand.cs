using Common.Application;

namespace Ordering.Application.Orders.AnswerProposal;

/// <summary>The customer's answer to an amendment they were asked about (ADR-335).</summary>
/// <remarks>No customer: the owner is read off the loaded order (§11.4). Not <c>IIdempotentCommand</c>, since the
/// same answer given again changes nothing.</remarks>
public sealed record AnswerProposalCommand(Guid OrderId, Guid ProposalId, bool Accept) : ICommand<Result>;
