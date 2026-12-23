namespace Common.TestSupport;

/// <summary>Starts a host that must refuse to start, and answers with why it refused.</summary>
/// <remarks>
/// <see cref="HeldStart.Create"/> keeps a failed start from disposing the provider the factory reads. A factory without
/// it can report <see cref="ObjectDisposedException"/> instead of its reason, which fails here as no refusal.
/// </remarks>
public static class StartRefusal
{
    /// <param name="unstartable">A factory that cannot start, disposed once it has answered.</param>
    /// <param name="start">The first use that builds the host, such as <c>factory.CreateClient()</c>.</param>
    public static Exception Ask<TFactory>(Func<TFactory> unstartable, Action<TFactory> start)
        where TFactory : IDisposable
    {
        using TFactory factory = unstartable();

        try
        {
            start(factory);
        }
        catch (Exception thrown)
        {
            return Reason(thrown);
        }

        throw Started();
    }

    /// <summary><see cref="Ask{TFactory}"/> for a start that is awaited.</summary>
    public static async Task<Exception> AskAsync<TFactory>(Func<TFactory> unstartable, Func<TFactory, Task> start)
        where TFactory : IDisposable
    {
        using TFactory factory = unstartable();

        try
        {
            await start(factory);
        }
        catch (Exception thrown)
        {
            return Reason(thrown);
        }

        throw Started();
    }

    private static Exception Reason(Exception thrown) =>
        thrown is ObjectDisposedException { ObjectName: nameof(IServiceProvider) }
            ? throw new InvalidOperationException(
                "The host reported a disposed provider, not why it refused to start: " +
                "its factory's CreateHost must return HeldStart.Create.",
                thrown)
            : thrown;

    private static InvalidOperationException Started() => new("The host started, so it refused nothing.");
}
