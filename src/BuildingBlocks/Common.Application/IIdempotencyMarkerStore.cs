namespace Common.Application;

/// <summary>§8.5's durable marker, written and decided on inside the command's own transaction (ADR-037).</summary>
/// <remarks>Only §6.3's <c>TransactionBehavior</c> writes it. A behaviour with work to do before the transaction may
/// read it first, and that read decides nothing the transaction's own does not.</remarks>
public interface IIdempotencyMarkerStore
{
    /// <summary>Whether a previous attempt under this key committed.</summary>
    Task<bool> ExistsAsync(string key, CancellationToken ct);

    /// <summary>Stages the marker, so it commits or rolls back with the work it guards.</summary>
    Task MarkAsync(string key, CancellationToken ct);
}
