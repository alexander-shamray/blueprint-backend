namespace Ordering.Infrastructure.Messaging;

/// <summary>A proposal's timer, sent by this service to itself; no contract, as the saga's are not (§9.6).</summary>
/// <param name="SupplementSequence">The payment whose time ran out, or null where it is the answer's (ADR-379).</param>
public sealed record ProposalExpired(Guid OrderId, Guid ProposalId, int? SupplementSequence = null);
