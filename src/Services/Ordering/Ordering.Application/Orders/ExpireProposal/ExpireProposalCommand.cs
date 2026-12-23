using Common.Application;

namespace Ordering.Application.Orders.ExpireProposal;

/// <summary>The time a customer had to answer a proposal has passed, or to pay its supplement; its timer says so
/// (ADR-335, ADR-374).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: a proposal already closed stays as it was closed (ADR-335).</remarks>
/// <param name="SupplementSequence">The payment whose time it was, or null for the answer.</param>
public sealed record ExpireProposalCommand(Guid OrderId, Guid ProposalId, int? SupplementSequence = null)
    : ICommand<Result>;
