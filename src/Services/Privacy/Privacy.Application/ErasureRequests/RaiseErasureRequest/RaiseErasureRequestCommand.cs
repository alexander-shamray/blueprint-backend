using Common.Application;

namespace Privacy.Application.ErasureRequests.RaiseErasureRequest;

/// <summary>Answers with the id of the request now open for the subject, which may be one already open.</summary>
/// <remarks>
/// No <c>CommandId</c>: asking again for a subject with a request of that kind open returns it. The kind is one of
/// <c>SubjectKind</c>'s names, and left out it is a customer (ADR-276).
/// </remarks>
public sealed record RaiseErasureRequestCommand(Guid SubjectId, string? SubjectKind = null) : ICommand<Result<Guid>>;
