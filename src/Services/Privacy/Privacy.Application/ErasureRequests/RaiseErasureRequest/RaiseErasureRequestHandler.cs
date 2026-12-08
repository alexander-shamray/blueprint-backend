using Common.Application;
using Microsoft.Extensions.Options;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests.RaiseErasureRequest;

/// <summary>Opens a request for a subject, or answers with the one of its kind already open and publishes nothing
/// (ADR-092, ADR-276).</summary>
public sealed class RaiseErasureRequestHandler(
    IErasureRequestRepository requests,
    IOptions<PrivacyOptions> options,
    TimeProvider clock)
    : ICommandHandler<RaiseErasureRequestCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(RaiseErasureRequestCommand command, CancellationToken ct)
    {
        SubjectKind kind = command.SubjectKind is null
            ? SubjectKind.Customer
            : Enum.Parse<SubjectKind>(command.SubjectKind);

        ErasureRequest? open = await requests.GetUnclosedForSubjectAsync(command.SubjectId, kind, ct);
        if (open is not null)
            return Result.Success(open.Id);

        PrivacyOptions settings = options.Value;
        (IReadOnlyList<string> responders, TimeSpan retentionLimit) = settings.For(kind);

        // A request with nobody to answer it would close on no answer at all, so it is refused (ADR-276).
        if (responders.Count == 0)
            return Result.Failure<Guid>(ErasureRequestErrors.NoHolderForKind);

        ErasureRequest request = ErasureRequest.Raise(
            Guid.CreateVersion7(),
            command.SubjectId,
            responders,
            settings.CompletionSlo,
            clock.GetUtcNow(),
            kind,
            retentionLimit);

        requests.Add(request);

        return Result.Success(request.Id);
    }
}
