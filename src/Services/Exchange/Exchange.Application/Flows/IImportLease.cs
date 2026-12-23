namespace Exchange.Application.Flows;

/// <summary>What keeps one replica's cycle on the imports at a time, so that no older page follows a newer one
/// (ADR-368).</summary>
public interface IImportLease
{
    /// <summary>Whether <paramref name="holder"/> still holds it, for as long as the unit of work lasts.</summary>
    Task<bool> HoldAsync(Guid holder, CancellationToken ct);
}
