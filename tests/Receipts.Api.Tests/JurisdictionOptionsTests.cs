using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Receipts.Infrastructure;
using Receipts.Infrastructure.Retention;
using Receipts.TestSupport;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>ADR-053 rule 1: a missing or impossible retention window is §15.4's failure at start.</summary>
public sealed class JurisdictionOptionsTests
{
    private const string Member = nameof(ReceiptsJurisdictionOptions.ReceiptRetention);

    [Theory]
    [InlineData(null)]
    [InlineData("00:00:00")]
    [InlineData("36501.00:00:00")]
    public void A_window_missing_or_out_of_range_fails_validation_and_is_named(string? window)
    {
        using ServiceProvider provider = Registered(window);

        Should.Throw<OptionsValidationException>(
                () => provider.GetRequiredService<IOptions<ReceiptsJurisdictionOptions>>().Value)
            .Message.ShouldContain(Member);
    }

    [Theory]
    [InlineData(ReceiptsApiFactory.InventedReceiptRetention)]
    [InlineData(ReceiptsJurisdictionOptions.MaximumWindow)]
    public void A_window_in_range_is_the_one_configured(string window)
    {
        using ServiceProvider provider = Registered(window);

        provider.GetRequiredService<IOptions<ReceiptsJurisdictionOptions>>().Value.ReceiptRetention
            .ShouldBe(TimeSpan.Parse(window, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_host_refuses_to_start_without_a_window()
    {
        using ReceiptsApiFactory without = new(
            HostSmokeTests.UnreachableSql,
            HostSmokeTests.UnreachableRabbit,
            receiptRetention: "");

        // The factory builds the host on first use, so the throw arrives here rather than at construction. Any
        // exception: a host that fails to start may report its own disposal. HostSmokeTests is the control, the
        // same unreachable host with a window.
        Should.Throw<Exception>(() => without.CreateClient());
    }

    // The production registration, with nothing it would connect to.
    private static ServiceProvider Registered(string? window)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Receipts"] = HostSmokeTests.UnreachableSql,
                    ["ConnectionStrings:RabbitMq"] = HostSmokeTests.UnreachableRabbit,
                    [$"{ReceiptsJurisdictionOptions.SectionName}:{Member}"] = window
                })
            .Build();
        ServiceCollection services = new();
        services.AddSingleton(configuration);
        services.AddReceiptsInfrastructure(configuration);

        return services.BuildServiceProvider();
    }
}
