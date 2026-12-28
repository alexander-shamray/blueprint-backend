namespace Notifications.Application.Push;

/// <summary>Why a push met a fault rather than an answer, which decides its retry and its count.</summary>
public enum PushFault
{
    /// <summary>No request reached the provider, or it said it took nothing: a 429, a 503, or its own code.</summary>
    Transient,

    /// <summary>A timeout once the request started, or a 5xx that does not say it took nothing (§9.7).</summary>
    Unconfirmed,

    /// <summary>The handshake failed, which is a deployment's trust store or a provider's certificate.</summary>
    Tls,

    /// <summary>The provider refused this deployment's credential, a deployment's fault and not the device's.</summary>
    Credential,

    /// <summary>FCM lacks a usable APNs or web push key for this registration's platform. It answers so for each
    /// such device and takes the rest, so it is treated as a rejection is (ADR-388) and counted apart.</summary>
    TargetCredential,

    /// <summary>The provider refused the request itself, a fault of one message and not its own (ADR-388).</summary>
    Rejected
}
