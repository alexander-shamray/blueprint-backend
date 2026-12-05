namespace Payments.Application;

/// <summary>
/// The service's two hosts, which compose its Application and Infrastructure layers differently (ADR-245).
/// </summary>
public enum PaymentsHost
{
    /// <summary>The endpoints, the bus and its consumers, and the outbox the service's commits fill.</summary>
    Api,

    /// <summary>The loops that pace themselves, on the same database and nothing else of the API's.</summary>
    Worker
}
