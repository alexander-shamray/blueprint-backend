namespace Ordering.Infrastructure.Messaging;

/// <summary>A proposal's timer, sent by this service to itself; no contract, as the saga's are not (§9.6).</summary>
public sealed record ProposalExpired(Guid OrderId, Guid ProposalId);
