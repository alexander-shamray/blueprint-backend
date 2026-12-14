using DotNet.Testcontainers.Containers;

namespace Common.TestSupport;

/// <summary>A container a new one takes the place of when its process dies at start-up.</summary>
/// <remarks>
/// <see cref="DaemonRetry"/> starts the same container again, and a SQL Server killed in its first second
/// leaves system files on which every later start of that container dies too.
/// </remarks>
public sealed class CrashReplacement<T>(
    Func<T> build,
    Func<T, CancellationToken, Task> start,
    TimeSpan backoff) : IAsyncDisposable
    where T : class, IAsyncDisposable
{
    /// <summary>The container that is running, or the last one built.</summary>
    public T Current { get; private set; } = build();

    public Task StartAsync(CancellationToken ct) =>
        DaemonRetry.RetryAsync(
            async token =>
            {
                try
                {
                    await start(Current, token);
                }
                catch (ContainerNotRunningException)
                {
                    Console.WriteLine($"A {typeof(T).Name} died at start-up; a new one takes its place.");

                    T dead = Current;
                    Current = build();
                    try
                    {
                        await dead.DisposeAsync();
                    }
                    catch (Exception e)
                    {
                        // The crash is the failure to report, and the resource reaper removes what is left behind.
                        Console.WriteLine($"The dead {typeof(T).Name} was not disposed: {e.Message}");
                    }

                    throw;
                }
            },
            backoff,
            ct);

    public ValueTask DisposeAsync() => Current.DisposeAsync();
}
