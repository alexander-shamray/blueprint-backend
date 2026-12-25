using Common.Application;
using Microsoft.Extensions.Options;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests.RaiseOwnErasureRequest;

/// <summary>Opens a request about the caller, always as a customer, or answers with the one already open or just
/// closed.</summary>
public sealed class RaiseOwnErasureRequestHandler(
    IErasureRequestRepository requests,
    ICurrentUser currentUser,
    IOptions<PrivacyOptions> options,
    TimeProvider clock)
    : ICommandHandler<RaiseOwnErasureRequestCommand, Result<Guid>>
{
    /// <summary>How long after a close the same caller gets that request back instead of a new one (ADR-389).</summary>
    public static readonly TimeSpan RepeatBound = TimeSpan.FromHours(1);

    public Task<Result<Guid>> HandleAsync(RaiseOwnErasureRequestCommand command, CancellationToken ct) =>
        ErasureRequestOpening.OpenAsync(
            requests,
            options.Value,
            clock,
            currentUser.Id,
            SubjectKind.Customer,
            RepeatBound,
            ct);
}
