namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by a picking service, on Ordering's queue, never published (ADR-314, ADR-330).</summary>
/// <remarks>A command carries no envelope and is deduplicated on the transport's id (§9.1, §9.5).</remarks>
public sealed record MarkOrderPacked(Guid OrderId);
