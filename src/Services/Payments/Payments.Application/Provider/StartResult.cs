namespace Payments.Application.Provider;

/// <summary>The provider's verdict on an <see cref="StartRequest"/>.</summary>
public abstract record StartResult
{
    private StartResult() { }

    public sealed record Authorised(string Reference) : StartResult;

    public sealed record Declined(string Reason) : StartResult;
}
