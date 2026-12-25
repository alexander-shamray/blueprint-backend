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

        return await ErasureRequestOpening.OpenAsync(
            requests,
            options.Value,
            clock,
            command.SubjectId,
            kind,
            repeatBound: null,
            ct);
    }
}
