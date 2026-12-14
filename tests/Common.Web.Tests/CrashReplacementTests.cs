using Common.TestSupport;
using DotNet.Testcontainers.Containers;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>When <see cref="CrashReplacement{T}"/> builds a new container, and when it keeps the one it has.</summary>
public class CrashReplacementTests
{
    private sealed class Server(int number, Func<bool> refuseDisposal) : IAsyncDisposable
    {
        public int Number { get; } = number;

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return refuseDisposal() ? throw new TimeoutException("pipe busy") : ValueTask.CompletedTask;
        }
    }

    private readonly List<Server> _built = [];

    private bool _refuseDisposal;

    private Server Build()
    {
        _built.Add(new Server(_built.Count + 1, () => _refuseDisposal));
        return _built[^1];
    }

    private static ContainerNotRunningException Crashed() => new("id", "", "", 1, null);

    [Fact]
    public async Task A_container_that_died_at_start_up_is_disposed_and_a_new_one_started()
    {
        CrashReplacement<Server> sql = new(
            Build,
            (server, _) => server.Number == 1 ? throw Crashed() : Task.CompletedTask,
            TimeSpan.Zero);

        await sql.StartAsync(TestContext.Current.CancellationToken);

        sql.Current.Number.ShouldBe(2);
        _built.Select(server => server.Disposed).ShouldBe([true, false]);
    }

    [Fact]
    public async Task A_start_the_daemon_refused_is_tried_again_on_the_same_container()
    {
        int starts = 0;
        CrashReplacement<Server> sql = new(
            Build,
            (_, _) => ++starts == 1 ? throw new TimeoutException("pipe busy") : Task.CompletedTask,
            TimeSpan.Zero);

        await sql.StartAsync(TestContext.Current.CancellationToken);

        starts.ShouldBe(2);
        _built.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_container_that_dies_on_every_attempt_fails_the_start_and_leaves_none_behind()
    {
        CrashReplacement<Server> sql = new(Build, (_, _) => throw Crashed(), TimeSpan.Zero);

        await Should.ThrowAsync<ContainerNotRunningException>(
            () => sql.StartAsync(TestContext.Current.CancellationToken));
        await sql.DisposeAsync();

        _built.ShouldAllBe(server => server.Disposed);
    }

    [Fact]
    public async Task A_disposal_the_daemon_refuses_does_not_hide_the_crash()
    {
        _refuseDisposal = true;
        CrashReplacement<Server> sql = new(Build, (_, _) => throw Crashed(), TimeSpan.Zero);

        await Should.ThrowAsync<ContainerNotRunningException>(
            () => sql.StartAsync(TestContext.Current.CancellationToken));

        _built.Count.ShouldBe(DaemonRetry.Attempts + 1);
    }
}
