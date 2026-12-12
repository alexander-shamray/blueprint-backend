using Common.Application;

namespace Ordering.Application.Orders.ExpireProposal;

/// <summary>The time a customer had to answer a proposal has passed; its timer says so (ADR-335).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: a proposal already closed stays as it was closed (ADR-335).</remarks>
public sealed record ExpireProposalCommand(Guid OrderId, Guid ProposalId) : ICommand<Result>;
