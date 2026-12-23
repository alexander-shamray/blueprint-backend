using Common.Application;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests;

/// <summary>What raising a request does once its subject is known, whoever asked (ADR-092, ADR-374).</summary>
internal static class ErasureRequestOpening
{
    public static async Task<Result<Guid>> OpenAsync(
        IErasureRequestRepository requests,
        PrivacyOptions settings,
        TimeProvider clock,
        Guid subjectId,
        SubjectKind kind,
        CancellationToken ct)
    {
        ErasureRequest? open = await requests.GetUnclosedForSubjectAsync(subjectId, kind, ct);
        if (open is not null)
            return Result.Success(open.Id);

        (IReadOnlyList<string> responders, TimeSpan retentionLimit) = settings.For(kind);

        // A request with nobody to answer it would close on no answer at all, so it is refused (ADR-276).
        if (responders.Count == 0)
            return Result.Failure<Guid>(ErasureRequestErrors.NoHolderForKind);

        ErasureRequest request = ErasureRequest.Raise(
            Guid.CreateVersion7(),
            subjectId,
            responders,
            settings.CompletionSlo,
            clock.GetUtcNow(),
            kind,
            retentionLimit);

        requests.Add(request);

        return Result.Success(request.Id);
    }
}
