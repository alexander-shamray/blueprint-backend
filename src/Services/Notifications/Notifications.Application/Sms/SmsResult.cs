namespace Notifications.Application.Sms;

/// <summary>The provider's answer to an <see cref="OutboundSms"/>.</summary>
public abstract record SmsResult
{
    private SmsResult() { }

    public sealed record Accepted : SmsResult;

    /// <summary>The provider will not send to this number, now or on a repeat.</summary>
    public sealed record Refused : SmsResult;
}
