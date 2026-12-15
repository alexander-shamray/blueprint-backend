namespace Receipts.Application.Fiscal;

/// <summary>Whatever issues a fiscal receipt for this deployment, over the neutral protocol (ADR-357).</summary>
public interface IFiscalChannel
{
    /// <summary>Asks for one receipt, with no unit of work open (§6.3); a repeat has the first one's answer.</summary>
    /// <exception cref="FiscalChannelUnavailableException">No answer yet, or none the protocol gives.</exception>
    Task<FiscalAnswer> IssueAsync(FiscalRequest request, CancellationToken ct);
}
