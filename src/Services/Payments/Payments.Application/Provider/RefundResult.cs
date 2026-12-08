namespace Payments.Application.Provider;

public abstract record RefundResult
{
    private RefundResult()
    {
    }

    public sealed record Succeeded : RefundResult;

    /// <summary>Taken, and settled later by a notification or a reconciliation.</summary>
    public sealed record Accepted : RefundResult;

    /// <summary>Made by a person, and settled by the channel's report alone: nobody can be asked (ADR-271).</summary>
    public sealed record AwaitingReport : RefundResult;

    public sealed record Declined(string Reason) : RefundResult;
}
