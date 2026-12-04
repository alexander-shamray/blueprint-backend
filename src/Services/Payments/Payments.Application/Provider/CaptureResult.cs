namespace Payments.Application.Provider;

public abstract record CaptureResult
{
    private CaptureResult()
    {
    }

    public sealed record Captured : CaptureResult;

    public sealed record Declined(string Reason) : CaptureResult;
}
