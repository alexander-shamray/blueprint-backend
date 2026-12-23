using Exchange.Domain.Sales;

namespace Exchange.Application.Sales;

/// <summary>Each location's numbers and its turn to send, written inside the unit of work (ADR-370).</summary>
public interface ISaleLanes
{
    /// <summary>The location's next number, held to the end of the unit so that a later one never commits first.
    /// </summary>
    /// <param name="code">What the source knows the location by, or null where it is known here already.</param>
    Task<long> NextNumberAsync(Guid locationId, string? code, CancellationToken ct);

    /// <summary>Ends the turn taken under <paramref name="lease"/>.</summary>
    /// <returns>Whether it was still held; where it was not, another host has asked the same thing since.</returns>
    Task<bool> EndTurnAsync(Guid locationId, DateTimeOffset lease, CancellationToken ct);

    /// <summary>Marks what a location's figures count, once Inventory holds them.</summary>
    Task CountedAsync(Guid locationId, SalesCounted counted, DateTimeOffset now, CancellationToken ct);
}

/// <summary>What a stock read's last page says of the sales its figures include (ADR-332).</summary>
/// <param name="Through">The number of the last accepted document the figures count.</param>
/// <param name="Settled">The documents whose orders were named to Inventory with the page.</param>
public sealed record SalesCounted(string Code, long Through, IReadOnlyList<DocumentId> Settled);
