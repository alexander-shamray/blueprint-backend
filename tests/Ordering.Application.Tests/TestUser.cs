using Common.Application;

namespace Ordering.Application.Tests;

/// <summary>A principal as a handler sees it, by its subject alone; a null one is §9.4's consumer.</summary>
internal sealed class TestUser(Guid? subject) : ICurrentUser
{
    public static readonly TestUser Nobody = new(null);

    public bool IsAuthenticated => subject is not null;

    public Guid Id => subject ?? throw new InvalidOperationException("No subject.");

    public bool TryGetId(out Guid id)
    {
        id = subject ?? Guid.Empty;
        return subject is not null;
    }

    public bool HasPermission(string permission) => false;
}
