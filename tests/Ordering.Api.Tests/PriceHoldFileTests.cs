using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;
using Ordering.Infrastructure.PriceHold;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>An operator changes how long a price is held on a running host, and a mistake changes nothing.</summary>
public sealed class PriceHoldFileTests : IDisposable
{
    private const string Good =
        """
        { "Ordering": { "PriceHold": { "Enabled": true, "DefaultWindow": "00:20:00", "Rules": [
          { "Currency": "KZT", "Measure": "UnitPrice", "From": 50000, "Window": "00:10:00" } ] } } }
        """;

    private const string Changed =
        """{ "Ordering": { "PriceHold": { "Enabled": true, "DefaultWindow": "00:25:00", "Rules": [] } } }""";

    private readonly string _directory = Directory.CreateTempSubdirectory("price-hold-").FullName;

    private string FilePath => Path.Combine(_directory, "price-hold.json");

    [Fact]
    public void With_no_file_there_nothing_is_held()
    {
        using HoldFactory factory = new(FilePath);

        Current(factory).Rules.ShouldBeEmpty();
        (Current(factory) with { Rules = PriceHoldRules.Off.Rules }).ShouldBe(PriceHoldRules.Off);
    }

    [Fact]
    public async Task A_file_that_arrives_and_changes_is_followed_without_a_restart()
    {
        using HoldFactory factory = new(FilePath);
        Current(factory).Enabled.ShouldBeFalse();

        Write(Good);
        await EventuallyAsync(() => Current(factory).DefaultWindow == TimeSpan.FromMinutes(20));
        Current(factory).Enabled.ShouldBeTrue();
        Current(factory).Rules.ShouldHaveSingleItem().From.ShouldBe(50_000m);

        Write(Changed);
        await EventuallyAsync(() => Current(factory).DefaultWindow == TimeSpan.FromMinutes(25));
        Current(factory).Rules.ShouldBeEmpty("the file is the rules, not an addition to them");
        factory.Errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{ "Ordering": { "PriceHold": { "Enabled": false, "DefaultWindow": "00:01:00" } } }""")]
    [InlineData("""{ "Ordering": { "PriceHold": { "Rules": [ { "Currency": "KZT", "Measure": "Weight" } ] } } }""")]
    [InlineData("""{ "Ordering": { "PriceHold": { "Enabled": """)]
    [InlineData(null)]
    public async Task A_file_broken_or_gone_keeps_the_rules_last_read_and_is_logged_once(string? broken)
    {
        Write(Good);
        using HoldFactory factory = new(FilePath);
        PriceHoldRules before = Current(factory);
        before.Enabled.ShouldBeTrue();

        Write(broken);
        await EventuallyAsync(() => !factory.Errors.IsEmpty);
        ((IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>()).Reload();

        Current(factory).ShouldBeEquivalentTo(before);
        factory.Errors.ShouldHaveSingleItem().ShouldContain("price", Case.Insensitive);

        Write(Changed);
        await EventuallyAsync(() => Current(factory).DefaultWindow == TimeSpan.FromMinutes(25));
        factory.Errors.Count.ShouldBe(1);
    }

    [Fact]
    public void A_file_that_goes_while_its_rules_are_read_keeps_the_rules_last_read()
    {
        VanishingFile file = new();
        using FileErrors errors = new();
        using ILoggerFactory logs = LoggerFactory.Create(logging => logging.AddProvider(errors));
        IConfigurationRoot configuration = new ConfigurationBuilder().Add(file).Build();
        using ReloadingPriceHoldRules rules = new(
            configuration,
            Options.Create(new OrderFulfilmentTimeouts()),
            logs.CreateLogger<ReloadingPriceHoldRules>());
        rules.Current.Enabled.ShouldBeTrue();

        file.GoesAtTheNextRead();

        rules.Current.Enabled.ShouldBeTrue("no reload may take the defaults for the rules of a file that is gone");
        errors.Errors.ShouldHaveSingleItem().ShouldContain("gone");
    }

    [Fact]
    public void A_file_out_of_bounds_at_the_first_read_stops_the_host()
    {
        Write("""{ "Ordering": { "PriceHold": { "ConsentTimeout": "00:00:30" } } }""");
        using HoldFactory factory = new(FilePath);

        Should.Throw<Exception>(() => factory.Services).ToString().ShouldContain("Ordering:PriceHold:ConsentTimeout");
    }

    /// <summary>Two sources' lists merge by index, so half of each would be the rules.</summary>
    [Fact]
    public void A_rule_in_any_other_source_stops_the_host()
    {
        using HoldFactory factory = new(FilePath, ("Ordering:PriceHold:Rules:0:Currency", "KZT"));

        Should.Throw<Exception>(() => factory.Services).ToString().ShouldContain("Ordering:PriceHold:Rules");
    }

    [Fact]
    public void The_file_changes_no_other_setting()
    {
        Write(
            """
            { "Ordering": { "PriceHold": { "File": "elsewhere", "Enabled": true }, "Pricing": { "Mode": "External" } },
              "ConnectionStrings": { "Ordering": "Server=elsewhere" } }
            """);
        using HoldFactory factory = new(FilePath);

        IConfiguration configuration = factory.Services.GetRequiredService<IConfiguration>();
        configuration["Ordering:PriceHold:Enabled"].ShouldBe("True");
        configuration["Ordering:PriceHold:File"].ShouldBe(FilePath);
        configuration["Ordering:Pricing:Mode"].ShouldBeNull();
        configuration.GetConnectionString("Ordering").ShouldBe(HostSmokeTests.UnreachableSql);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static PriceHoldRules Current(HoldFactory factory) =>
        factory.Services.GetRequiredService<IPriceHoldRules>().Current;

    /// <summary>In one step, as the kubelet swaps a mounted file, so no reload reads half of it.</summary>
    private void Write(string? content)
    {
        string next = Path.Combine(_directory, "next");
        if (content is not null)
            File.WriteAllText(next, content);

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (content is null)
                    File.Delete(FilePath);
                else
                    File.Move(next, FilePath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 50)
            {
                // Windows refuses while a reload has the file open.
                Thread.Sleep(20);
            }
        }
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        using CancellationTokenSource bounded =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bounded.CancelAfter(TimeSpan.FromSeconds(30));
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(50), bounded.Token);
    }

    /// <summary>A file gone between two keys of one read, as a reload another event raised can find it.</summary>
    private sealed class VanishingFile : ConfigurationProvider, IConfigurationSource
    {
        private bool _going;

        public VanishingFile()
        {
            Data[PriceHoldOptions.FileReadKey] = "true";
            Data[$"{PriceHoldOptions.SectionName}:Enabled"] = "true";
        }

        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void GoesAtTheNextRead()
        {
            _going = true;
            OnReload();
            OnReload();
        }

        public override bool TryGet(string key, out string? value)
        {
            if (_going && key != PriceHoldOptions.FileReadKey)
                Data.Clear();
            return base.TryGet(key, out value);
        }
    }

    private sealed class HoldFactory(string path, params (string Key, string Value)[] settings)
        : OrderingApiFactory(HostSmokeTests.UnreachableSql, HostSmokeTests.UnreachableRabbit)
    {
        private readonly FileErrors _log = new();

        public ConcurrentQueue<string> Errors => _log.Errors;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting(PriceHoldFile.PathKey, path);
            foreach ((string key, string value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureLogging(logging => logging.AddProvider(_log));
        }
    }

    /// <summary>The errors about a file alone, since this host's database and broker are out of reach.</summary>
    private sealed class FileErrors : ILoggerProvider
    {
        public ConcurrentQueue<string> Errors { get; } = new();

        public ILogger CreateLogger(string categoryName) =>
            new Log(
                this,
                categoryName.Contains("SwitchFile", StringComparison.Ordinal)
                    || categoryName.Contains("PriceHold", StringComparison.Ordinal));

        public void Dispose()
        {
        }

        private sealed class Log(FileErrors owner, bool heard) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            void ILogger.Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (heard && logLevel == LogLevel.Error)
                    owner.Errors.Enqueue(formatter(state, exception));
            }
        }
    }
}
