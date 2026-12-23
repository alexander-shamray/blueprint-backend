using Common.Application;
using Microsoft.Extensions.Options;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests.RaiseOwnErasureRequest;

/// <summary>Opens a request about the caller, always as a customer, or answers with the one already open.</summary>
public sealed class RaiseOwnErasureRequestHandler(
    IErasureRequestRepository requests,
    ICurrentUser currentUser,
    IOptions<PrivacyOptions> options,
    TimeProvider clock)
    : ICommandHandler<RaiseOwnErasureRequestCommand, Result<Guid>>
{
    public Task<Result<Guid>> HandleAsync(RaiseOwnErasureRequestCommand command, CancellationToken ct) =>
        ErasureRequestOpening.OpenAsync(
            requests,
            options.Value,
            clock,
            currentUser.Id,
            SubjectKind.Customer,
            ct);
}
