namespace Notifications.Application.Sms;

/// <summary>Why a text message met a fault rather than an answer, which decides its log line and its count.</summary>
/// <remarks>None is unconfirmed, as a mail's can be: a repeat under one id sends nothing twice (ADR-269).</remarks>
public enum SmsFault
{
    /// <summary>No answer, or one that says to ask again: a 408, a 429 or a 5xx.</summary>
    Transient,

    /// <summary>The provider refused this host's key, a deployment's fault and not the customer's.</summary>
    Credential,

    /// <summary>An answer the protocol does not define, or one whose body contradicts its status.</summary>
    Rejected
}
