using Common.Application;

namespace Privacy.Application.ErasureRequests.RaiseOwnErasureRequest;

/// <summary>A customer asks for their own erasure (ADR-374); answers as the staff command does.</summary>
/// <remarks>It has no subject to fill in, which is §11.4's mechanism: the handler reads the caller's.</remarks>
public sealed record RaiseOwnErasureRequestCommand : ICommand<Result<Guid>>;
