using Common.Application;

namespace Ordering.Application.Orders.Packing.ClaimOrder;

/// <summary>Hold a confirmed order for the caller to pack (ADR-330).</summary>
/// <remarks>No packer: it is read off the principal (§11.4). Not <c>IIdempotentCommand</c>, since taking a claim
/// one already holds keeps it.</remarks>
public sealed record ClaimOrderCommand(Guid OrderId) : ICommand<Result>;
