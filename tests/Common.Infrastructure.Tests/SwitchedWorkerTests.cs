using System.Diagnostics;
using Common.Application;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Switching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>A worker loop checks its switch on each tick and skips the pass while it is off (ADR-113).</summary>
public class SwitchedWorkerTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(20);

    /// <summary>What ends a broken run alone, since a starved machine may hold a tick back for seconds.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    /// <summary>A control's statements that show the loops have had their ticks, however slow the machine is.</summary>
    private const int Several = 3;

    private static ServiceProvider Build(List<string> statements, params string[] off)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new InboxTable("probe"));
        services.AddSingleton(new RetentionPolicy { Interval = Tick });
        services.AddOptions<OperatorSwitchOptions>().Configure(o => o.Off = [.. off]);
        services.AddSingleton<OperatorSwitches>();
        services.AddSingleton<RetentionPurgeService>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<RetentionPurgeService>());

        IDbConnectionFactory factory = Substitute.For<IDbConnectionFactory>();
        factory.Create().Returns(_ => new RecordingDbConnection(statements));
        services.AddSingleton(factory);

        return services.BuildServiceProvider();
    }

    private static RetentionPurgeService Worker(ServiceProvider provider) =>
        provider.GetRequiredService<RetentionPurgeService>();

    /// <summary>Waits until the control has made <see cref="Several"/> statements, or <see cref="Patience"/> ends.</summary>
    private static async Task UntilSeveral(List<string> control)
    {
        long started = Stopwatch.GetTimestamp();
        while (control.Count < Several && Stopwatch.GetElapsedTime(started) < Patience)
            await Task.Delay(Tick, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_loop_whose_switch_is_off_runs_no_pass()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        List<string> off = [];
        List<string> on = [];
        await using ServiceProvider switchedOff = Build(off, RetentionPurgeService.Name);
        await using ServiceProvider control = Build(on, "some-other-worker");

        await Worker(switchedOff).StartAsync(ct);
        await Worker(control).StartAsync(ct);
        await UntilSeveral(on);
        await Worker(control).StopAsync(ct);
        await Worker(switchedOff).StopAsync(ct);

        on.Count.ShouldBeGreaterThanOrEqualTo(Several, "the control ran, so the switched-off loop had its ticks");
        off.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_same_loop_runs_passes_when_its_switch_is_not_listed()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        List<string> statements = [];
        await using ServiceProvider provider = Build(statements, "some-other-worker");

        await Worker(provider).StartAsync(ct);
        await UntilSeveral(statements);
        await Worker(provider).StopAsync(ct);

        statements.Count.ShouldBeGreaterThanOrEqualTo(Several);
    }

    [Fact]
    public async Task A_switch_for_a_worker_the_host_runs_is_declared_and_one_for_a_typo_is_not()
    {
        List<string> statements = [];
        await using ServiceProvider provider = Build(statements, RetentionPurgeService.Name, "retention-pruge");

        provider.GetRequiredService<OperatorSwitches>().Undeclared.ShouldBe(["retention-pruge"]);
    }
}
