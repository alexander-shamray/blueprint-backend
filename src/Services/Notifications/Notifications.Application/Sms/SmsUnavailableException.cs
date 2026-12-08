namespace Notifications.Application.Sms;

/// <summary>A text message that met a fault rather than an answer: the row backs off.</summary>
public sealed class SmsUnavailableException : Exception
{
    public SmsUnavailableException()
    {
    }

    public SmsUnavailableException(string message)
        : base(message)
    {
    }

    public SmsUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The adapter's form, whose message quotes nothing the provider sent (§13.4).</summary>
    public SmsUnavailableException(string message, SmsFault cause)
        : base(message) => Cause = cause;

    public SmsFault Cause { get; }
}
