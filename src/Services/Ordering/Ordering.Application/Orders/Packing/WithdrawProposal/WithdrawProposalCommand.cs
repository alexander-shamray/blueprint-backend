using Common.Application;

namespace Ordering.Application.Orders.Packing.WithdrawProposal;

/// <summary>Take back a proposal the customer has not answered, under the caller's claim (ADR-335).</summary>
/// <remarks>Names the proposal, so a late repeat never takes back the one made after it (ADR-335).</remarks>
public sealed record WithdrawProposalCommand(Guid OrderId, Guid ProposalId) : ICommand<Result>;
