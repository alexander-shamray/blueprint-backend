using Common.Application;

namespace Ordering.Api.Tests;

/// <summary>The given subject signed in, or nobody, as for a message or a worker's pass.</summary>
internal sealed class Caller(Guid? subject) : ICurrentUser
{
    public bool IsAuthenticated => subject is not null;

    public Guid Id => subject ?? throw new InvalidOperationException("No subject.");

    public bool TryGetId(out Guid id)
    {
        id = subject.GetValueOrDefault();
        return subject is not null;
    }

    public bool HasPermission(string permission) => IsAuthenticated;
}
