using Common.Application;

namespace Privacy.Application.ErasureRequests;

/// <summary>Every <see cref="Error"/> is constructed here, so <c>Code</c> stays closed (§10.5).</summary>
public static class ErasureRequestErrors
{
    public static readonly Error NotFound =
        Error.NotFound("erasure_request.not_found", "No erasure request under that identifier.");

    public static readonly Error Closed =
        Error.Rule("erasure_request.closed", "The request has closed, so it no longer holds the subject to ask about.");

    public static readonly Error NoHolderForKind =
        Error.Rule(
            "erasure_request.no_holder_for_kind",
            "This deployment names no holder of that kind of subject's data, so there is nobody to ask.");

    /// <summary>The aggregate's own reason, which names holders and never the subject.</summary>
    public static Error AmendmentRefused(string why) => Error.Rule("erasure_request.amendment_refused", why);
}
