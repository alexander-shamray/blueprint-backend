using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Receipts.Application.Fiscal;
using Receipts.Domain.Documents;
using Receipts.Infrastructure.Fiscal;
using Shouldly;
using Xunit;
using FiscalRegistration = Receipts.Infrastructure.Fiscal.DependencyInjection;

namespace Receipts.Api.Tests;

/// <summary>What the host refuses to start without, or on (§15.4, ADR-357).</summary>
public sealed class FiscalSettingsTests
{
    [Theory]
    [InlineData(FiscalRegistration.BaseUrlKey, null)]
    [InlineData(FiscalRegistration.BaseUrlKey, "fiscal.example.test")]
    [InlineData(FiscalRegistration.BaseUrlKey, "ftp://fiscal.example.test")]
    [InlineData(FiscalRegistration.BaseUrlKey, "http://fiscal.example.test")]
    [InlineData(FiscalRegistration.BaseUrlKey, "https://someone@fiscal.example.test")]
    [InlineData(FiscalRegistration.BaseUrlKey, "https://fiscal.example.test/?tenant=1")]
    [InlineData(FiscalRegistration.ApiKeyKey, null)]
    [InlineData(FiscalRegistration.ApiKeyKey, " ")]
    public void An_address_or_a_key_that_cannot_serve_refuses_the_host(string key, string? value) =>
        Should.Throw<InvalidOperationException>(() => Registered(Environments.Production, (key, value)))
            .Message.ShouldContain(key);

    [Theory]
    [InlineData("Fiscal:Channels:cash-office:BaseUrl", null)]
    [InlineData("Fiscal:Channels:cash-office:BaseUrl", "http://cash.example.test")]
    [InlineData("Fiscal:Channels:cash-office:ApiKey", null)]
    [InlineData("Fiscal:ByPaymentChannel:cash", "cash-ofice")]
    [InlineData("Fiscal:ByPaymentChannel:cash", "")]
    [InlineData("Fiscal:PaymentMeans:cash", "Not A Code")]
    public void A_further_channel_or_a_map_that_cannot_serve_refuses_the_host(string key, string? value) =>
        Should.Throw<InvalidOperationException>(
                () => Registered(Environments.Production, [.. CashOffice, (key, value)]))
            .Message.ShouldContain(key);

    [Theory]
    [InlineData("Default")]
    [InlineData("cash office")]
    public void A_channel_name_that_is_the_defaults_or_no_name_refuses_the_host(string name) =>
        Should.Throw<InvalidOperationException>(() => Registered(
                Environments.Production,
                ($"Fiscal:Channels:{name}:BaseUrl", "https://cash.example.test")))
            .Message.ShouldContain("Fiscal:Channels");

    [Fact]
    public void Each_configured_channel_is_served_and_no_other()
    {
        using ServiceProvider provider = Registered(Environments.Production, CashOffice);
        FiscalChannels channels = provider.GetRequiredService<FiscalChannels>();

        channels.For(FiscalRoutes.Default).ShouldNotBeNull();
        channels.For("cash-office").ShouldNotBeNull();
        Should.Throw<FiscalChannelUnavailableException>(() => channels.For("gone")).Message.ShouldContain("gone");

        // A configuration key has no case, so neither has the payment channel's name in one.
        provider.GetRequiredService<FiscalRoutes>().For([new ReceiptPayment("pay-1", 90m, "Cash")])
            .ShouldBe("cash-office");
    }

    [Fact]
    public void Plain_http_serves_development_alone() =>
        Should.NotThrow(() => Registered(
            Environments.Development,
            (FiscalRegistration.BaseUrlKey, "http://fiscal.example.test")));

    [Theory]
    [InlineData(nameof(FiscalOptions.SellerName), null)]
    [InlineData(nameof(FiscalOptions.SellerTaxId), null)]
    [InlineData(nameof(FiscalOptions.GiveUpAge), "00:00:59")]
    [InlineData(nameof(FiscalOptions.GiveUpAge), "365.00:00:01")]
    public void A_seller_unnamed_or_an_age_out_of_range_fails_validation(string member, string? value)
    {
        using ServiceProvider provider = Registered(
            Environments.Production,
            ($"{FiscalOptions.SectionName}:{member}", value));

        Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IOptions<FiscalOptions>>().Value)
            .Message.ShouldContain(member);
    }

    [Fact]
    public void A_receipt_is_asked_for_over_a_day_unless_the_deployment_says_otherwise()
    {
        using ServiceProvider provider = Registered(Environments.Production);

        provider.GetRequiredService<IOptions<FiscalOptions>>().Value.GiveUpAge.ShouldBe(TimeSpan.FromDays(1));
    }

    [Fact]
    public void A_late_receipt_is_reported_while_it_is_still_asked_for()
    {
        using ServiceProvider provider = Registered(
            Environments.Production,
            ($"{FiscalOptions.SectionName}:{nameof(FiscalOptions.GiveUpAge)}", "00:10:00"));

        provider.GetRequiredService<IOptions<FiscalOptions>>().Value.OverdueAge.ShouldBe(TimeSpan.FromMinutes(5));
    }

    private static readonly (string Key, string? Value)[] CashOffice =
    [
        ("Fiscal:Channels:cash-office:BaseUrl", "https://cash.example.test"),
        ("Fiscal:Channels:cash-office:ApiKey", "not-a-real-key"),
        ("Fiscal:ByPaymentChannel:cash", "cash-office")
    ];

    private static ServiceProvider Registered(string environment, params (string Key, string? Value)[] changes)
    {
        Dictionary<string, string?> settings = new()
        {
            [FiscalRegistration.BaseUrlKey] = "https://fiscal.example.test",
            [FiscalRegistration.ApiKeyKey] = "not-a-real-key",
            ["Fiscal:SellerName"] = "Example Shop",
            ["Fiscal:SellerTaxId"] = "000000000"
        };
        foreach ((string key, string? value) in changes)
            settings[key] = value;

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        ServiceCollection services = new();
        services.AddSingleton(configuration);
        services.AddFiscalChannel(configuration, new HostingEnvironment { EnvironmentName = environment });

        return services.BuildServiceProvider();
    }
}
