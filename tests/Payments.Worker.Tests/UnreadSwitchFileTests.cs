using Common.Infrastructure.Switching;
using Common.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shouldly;
using Xunit;

namespace Payments.Worker.Tests;

/// <summary>The file is Common.Web's and the check is the messaging block's, and neither references the other, so
/// a host that has both is where the key between them is proved (§13.5).</summary>
public sealed class UnreadSwitchFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("unread-switch-").FullName;

    private string FilePath => Path.Combine(_directory, "switches.json");

    [Fact]
    public async Task A_file_that_reloads_broken_keeps_its_name_off_and_is_degraded_until_it_is_mended()
    {
        await File.WriteAllTextAsync(
            FilePath,
            """{ "Switches": { "Off": [ "a-loop" ] } }""",
            TestContext.Current.CancellationToken);
        IConfigurationRoot configuration = new ConfigurationBuilder().AddOperatorSwitchFile(FilePath).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddOperatorSwitches(configuration);
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        OperatorSwitches switches = provider.GetRequiredService<OperatorSwitches>();

        await File.WriteAllTextAsync(FilePath, "{", TestContext.Current.CancellationToken);
        configuration.Reload();

        switches.IsOff("a-loop").ShouldBeTrue();
        HealthReportEntry broken = await Ready(provider);
        broken.Status.ShouldBe(HealthStatus.Degraded, "Degraded answers 200, so the pod stays in service");
        broken.Description.ShouldNotBeNull().ShouldContain(FilePath);
        broken.Description.ShouldContain("a-loop");

        await File.WriteAllTextAsync(
            FilePath,
            """{ "Switches": { "Off": [] } }""",
            TestContext.Current.CancellationToken);
        configuration.Reload();

        switches.IsOff("a-loop").ShouldBeFalse();
        (await Ready(provider)).Status.ShouldBe(HealthStatus.Healthy);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static async Task<HealthReportEntry> Ready(ServiceProvider provider)
    {
        HealthReport report = await provider
            .GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(TestContext.Current.CancellationToken);

        return report.Entries[OperatorSwitchHealthCheck.Name];
    }
}
