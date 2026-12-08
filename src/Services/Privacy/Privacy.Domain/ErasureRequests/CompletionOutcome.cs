namespace Privacy.Domain.ErasureRequests;

/// <summary>What a holder's completion did to a request.</summary>
public enum CompletionOutcome
{
    /// <summary>A holder in the stored set is counted, and was not before.</summary>
    Counted,

    /// <summary>A holder already counted answered again, as a reissue makes it; the larger count is kept.</summary>
    Repeated,

    /// <summary>A name outside the stored set: recorded, flagged and never counted.</summary>
    Unexpected,

    /// <summary>A holder in the set keeps records past what the request admits: recorded and not counted
    /// (ADR-276).</summary>
    RetainedTooLong,

    /// <summary>The request had already closed, so there is nothing left to record.</summary>
    Ignored,
}
