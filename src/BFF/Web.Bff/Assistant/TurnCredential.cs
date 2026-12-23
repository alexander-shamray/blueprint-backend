namespace Web.Bff.Assistant;

/// <summary>The <c>Authorization</c> of the request that started a turn or opened a scan, for it alone.</summary>
/// <remarks>
/// It flows with the turn's own execution and is kept nowhere else, so no other conversation or request can read it,
/// and nothing renews it: a turn that outlives the token is refused by the callee (ADR-365, §11.3).
/// </remarks>
internal sealed class TurnCredential
{
    private readonly AsyncLocal<string?> _held = new();

    /// <summary>Null outside a turn and a scan's opening.</summary>
    public string? Current => _held.Value;

    /// <summary>Runs <paramref name="start"/>, and whatever it starts, under the header given; the caller's own flow
    /// is as it was once this returns.</summary>
    public T Under<T>(string? authorization, Func<T> start)
    {
        string? before = _held.Value;
        _held.Value = authorization;

        try
        {
            return start();
        }
        finally
        {
            _held.Value = before;
        }
    }
}
