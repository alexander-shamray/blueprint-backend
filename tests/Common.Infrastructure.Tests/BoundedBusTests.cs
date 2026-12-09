using System.Text.RegularExpressions;
using Common.TestSupport;
using MassTransit;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>What <see cref="BoundedBus"/> ends, and that no test starts or stops a bus beside it.</summary>
public sealed partial class BoundedBusTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);

    /// <summary>Far above any bound here, so a call that outlives its own fails the test.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private static string Root { get; } = RepositoryRoot();

    [Fact]
    public async Task A_start_that_ignores_its_cancelled_token_is_abandoned()
    {
        IBusControl bus = Substitute.For<IBusControl>();
        bus.StartAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<BusHandle>().Task);

        Task start = BoundedBus.StartAsync(bus, Short);

        await Ended(start);
        await Should.ThrowAsync<TimeoutException>(start);
    }

    [Fact]
    public async Task A_start_that_ends_at_its_cancelled_token_fails_with_its_own_reason()
    {
        IBusControl bus = Substitute.For<IBusControl>();
        bus.StartAsync(Arg.Any<CancellationToken>()).Returns(call => RefusedAt(call.Arg<CancellationToken>()));

        // Seconds between the two bounds, so a loaded runner does not reach the second first.
        Task start = BoundedBus.StartAsync(bus, TimeSpan.FromSeconds(3));

        await Ended(start);
        (await Should.ThrowAsync<InvalidOperationException>(start)).Message.ShouldBe("access refused");
    }

    [Fact]
    public async Task A_stop_that_never_ends_is_abandoned_with_a_warning_and_no_failure()
    {
        IBusControl bus = Substitute.For<IBusControl>();
        bus.Address.Returns(new Uri("loopback://held/"));
        bus.StopAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource().Task);

        Task stop = BoundedBus.StopAsync(bus, Short);

        await Ended(stop);
        await stop;
        TestContext.Current.Warnings.ShouldNotBeNull().ShouldContain(warning => warning.Contains("loopback://held/"));
    }

    [Fact]
    public void No_test_starts_or_stops_a_bus_but_through_the_helper()
    {
        string helper = Path.Combine(Root, "tests", "Common.TestSupport", "BoundedBus.cs");
        string[] files = Directory.GetFiles(Path.Combine(Root, "tests"), "*.cs", SearchOption.AllDirectories);

        files.Select(file => Path.GetFileName(Path.GetDirectoryName(file)!)).ShouldContain("Privacy.Api.Tests");
        RawCalls(File.ReadAllText(helper)).Count.ShouldBe(2, "a scan blind to the helper's own calls sees none");
        files
            .Where(file => file != helper)
            .SelectMany(file => RawCalls(File.ReadAllText(file))
                .Select(call => $"{Path.GetRelativePath(Root, file)}: {call}"))
            .ShouldBeEmpty("a raw start or stop can hang the run, so it goes through BoundedBus");
    }

    [Theory]
    [InlineData("IBusControl bus = Build(); await bus.StartAsync(ct);")]
    [InlineData("IBusControl? bus = null; await bus!.StopAsync(ct);")]
    [InlineData("IBusControl bus = Build(); bus?.Stop();")]
    [InlineData("IBusControl bus = Build(); await Retry(bus.StartAsync);")]
    [InlineData("IBusControl bus = Build(); await bus\n    .StartAsync(ct);")]
    [InlineData("Task Run(IBusControl control) => control.StartAsync(ct);")]
    [InlineData("var bus = provider.GetRequiredService<IBusControl>(); await bus.StartAsync(ct);")]
    [InlineData("var bus = Bus.Factory.CreateUsingRabbitMq(c => { c.Host(a); }); await bus.StartAsync(ct);")]
    [InlineData("await provider.GetRequiredService<IBusControl>().StartAsync(ct);")]
    [InlineData("await Bus.Factory\n    .CreateUsingRabbitMq(c => { c.Host(a); })\n    .DeployAsync(ct);")]
    [InlineData("var bus = Bus.Factory.CreateUsingInMemory(c => { }); await bus.StartAsync(ct);")]
    [InlineData("await Bus.Factory.CreateUsingInMemory(c => { }).StartAsync(ct);")]
    [InlineData("BusHandle handle = await Started(); await handle.StopAsync(ct);")]
    [InlineData("await instance.BusControl.StartAsync(ct);")]
    public void A_raw_call_is_found_however_it_is_spelt(string source) =>
        RawCalls(source).ShouldHaveSingleItem();

    [Theory]
    [InlineData("IBusControl bus = Build(); await BoundedBus.StartAsync(bus);")]
    [InlineData("IBusControl bus = Build(); await host.StartAsync(ct); // bus.StartAsync(ct)")]
    [InlineData("IBusControl bus = Substitute.For<IBusControl>(); bus.StartAsync(Arg.Any<CancellationToken>());")]
    [InlineData("await DaemonRetry.RetryBoundedAsync(t => Bus.Factory.CreateUsingRabbitMq(c => { }).DeployAsync(t));")]
    public void A_bounded_call_and_another_types_start_are_not(string source) =>
        RawCalls(source).ShouldBeEmpty();

    private static async Task Ended(Task task) =>
        (await Task.WhenAny(task, Task.Delay(Patience, TestContext.Current.CancellationToken))).ShouldBe(task);

    private static async Task<BusHandle> RefusedAt(CancellationToken cancelled)
    {
        TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using CancellationTokenRegistration registration = cancelled.Register(stopped.SetResult);
        await stopped.Task;
        throw new InvalidOperationException("access refused");
    }

    /// <summary>Each start, stop or deploy of a bus in a file, by the names the file gives one.</summary>
    /// <remarks>
    /// Text, not types: a bus held under another file's declaration is missed. A substitute's setup starts nothing, and
    /// <see cref="DaemonRetry"/>'s bounded retry abandons its call as the helper does.
    /// </remarks>
    private static List<string> RawCalls(string source)
    {
        string code = AroundDot().Replace(SourceCode.Code(source), ".");
        foreach (string bounded in SourceCode.Calls(code, "DaemonRetry.RetryBoundedAsync("))
            code = code.Replace(bounded, string.Empty, StringComparison.Ordinal);
        foreach (string factory in (string[])["Bus.Factory.CreateUsingRabbitMq(", "Bus.Factory.CreateUsingInMemory("])
        {
            foreach (string built in SourceCode.Calls(code, factory))
                code = code.Replace(built, "BusControl", StringComparison.Ordinal);
        }

        code = code.Replace(".GetRequiredService<IBusControl>()", ".BusControl", StringComparison.Ordinal);

        HashSet<string> buses = [.. Declared().Matches(code).Select(found => found.Groups["name"].Value), "BusControl"];
        return
        [
            .. Call().Matches(code)
                .Where(found => buses.Contains(found.Groups["name"].Value))
                .Select(found => found.Value)
        ];
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException($"No Platform.slnx above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"\s*\.\s*")]
    private static partial Regex AroundDot();

    [GeneratedRegex(@"\b(?:IBusControl|BusHandle)\??\s+(?<name>\w+)|\bvar\s+(?<name>\w+)\s*=[^;]*\bBusControl\s*;")]
    private static partial Regex Declared();

    [GeneratedRegex(@"\b(?<name>\w+)[!?]*\.(?:Start|Stop|Deploy)(?:Async)?\b(?!\(Arg\.)")]
    private static partial Regex Call();
}
