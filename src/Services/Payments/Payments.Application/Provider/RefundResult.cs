namespace Payments.Application.Provider;

public abstract record RefundResult
{
    private RefundResult()
    {
    }

    public sealed record Succeeded : RefundResult;

    /// <summary>Taken, and settled later by a notification or a reconciliation.</summary>
    public sealed record Accepted : RefundResult;

    public sealed record Declined(string Reason) : RefundResult;
}
