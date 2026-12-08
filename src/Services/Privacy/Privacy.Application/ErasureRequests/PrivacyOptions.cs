using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests;

/// <summary>
/// What a request is raised with (ADR-092): the holders that must answer, and how long they have. Nothing here is a
/// constant, because the periods are the adopter's reading of the law (ADR-053).
/// </summary>
public sealed class PrivacyOptions
{
    public const string SectionName = "Privacy";

    /// <summary>
    /// The holders expected to answer about a customer, read once when a request is raised and stored on it, so a
    /// later change moves no request already open.
    /// </summary>
    public IReadOnlyList<string> Responders { get; set; } = [];

    /// <summary>How long a request may stay open before it is overdue.</summary>
    public TimeSpan CompletionSlo { get; set; }

    /// <summary>The holders expected to answer about a worker, stored as the others are; empty where the deployment
    /// keeps no worker's data, and then no request about one is raised (ADR-276).</summary>
    public IReadOnlyList<string> WorkerResponders { get; set; } = [];

    /// <summary>How long after a request about a worker a holder may still keep a record the law has it keep; zero for
    /// none. A reissue takes it to an open request when it is longer (ADR-276).</summary>
    public TimeSpan WorkerRetentionLimit { get; set; }

    /// <summary>Who answers about a subject of this kind, and how long one of them may keep a record.</summary>
    public (IReadOnlyList<string> Responders, TimeSpan RetentionLimit) For(SubjectKind kind) => kind switch
    {
        SubjectKind.Customer => (Responders, TimeSpan.Zero),
        SubjectKind.Worker => (WorkerResponders, WorkerRetentionLimit),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No set is configured for this kind.")
    };
}
