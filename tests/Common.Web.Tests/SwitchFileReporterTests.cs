using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>A reload that cannot be read is logged as an error, since a configuration source has no logger.</summary>
public sealed class SwitchFileReporterTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("switch-reporter-").FullName;

    private string FilePath => Path.Combine(_directory, "switches.json");

    [Fact]
    public async Task A_file_that_breaks_under_a_running_host_is_logged_once_and_its_switches_hold()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, """{ "Switches": { "Off": [ "orders" ] } }""", ct);
        ErrorLog log = new();
        using IHost host = Build(log);
        await host.StartAsync(ct);

        // Followed by the file watcher, not reloaded by hand, since that is the path a mounted ConfigMap takes.
        await File.WriteAllTextAsync(FilePath, """{ "Switches": { "Off": [ """, ct);
        await EventuallyAsync(() => !log.Errors.IsEmpty, ct);

        IConfigurationRoot configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
        configuration["Switches:Off:0"].ShouldBe("orders");
        string error = log.Errors.ShouldHaveSingleItem();
        error.ShouldContain(FilePath);

        // Another source reloading raises the same token, and the failure has been reported.
        configuration.Providers.OfType<ReloadingSource>().Single().Raise();
        log.Errors.Count.ShouldBe(1);
        configuration["Switches:Off:0"].ShouldBe("orders");

        await host.StopAsync(ct);
    }

    [Fact]
    public async Task A_file_that_broke_before_the_host_started_is_logged_at_start()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, """{ "Switches": { "Off": [ "orders" ] } }""", ct);
        ErrorLog log = new();
        using IHost host = Build(log);

        await File.WriteAllTextAsync(FilePath, "{", ct);
        ((IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>()).Reload();
        log.Errors.ShouldBeEmpty("nothing reports before the host starts");

        await host.StartAsync(ct);

        log.Errors.ShouldHaveSingleItem();
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task The_same_fault_is_logged_again_once_the_file_has_been_read_or_removed_in_between()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ErrorLog log = new();
        using IHost host = Build(log);
        await host.StartAsync(ct);
        IConfigurationRoot configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();

        // The watcher may reload beside each call, which the count must survive.
        await File.WriteAllTextAsync(FilePath, "{", ct);
        configuration.Reload();
        configuration.Reload();
        log.Errors.Count.ShouldBe(1);

        File.Delete(FilePath);
        configuration.Reload();
        await File.WriteAllTextAsync(FilePath, "{", ct);
        configuration.Reload();
        log.Errors.Count.ShouldBe(2);

        await host.StopAsync(ct);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private IHost Build(ErrorLog log)
    {
        HostApplicationBuilder builder = TelemetryHost.Builder();
        builder.Configuration.Sources.Add(new ReloadingSource());
        builder.Configuration.AddOperatorSwitchFile(FilePath);
        builder.AddCommonWebDefaults();
        builder.Logging.AddProvider(log);

        return builder.Build();
    }

    private static async Task EventuallyAsync(Func<bool> condition, CancellationToken ct)
    {
        using CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(TimeSpan.FromSeconds(30));
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(50), bounded.Token);
    }

    /// <summary>A source beside the file that reloads on its own.</summary>
    private sealed class ReloadingSource : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void Raise() => OnReload();
    }

    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Errors { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Errors.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
