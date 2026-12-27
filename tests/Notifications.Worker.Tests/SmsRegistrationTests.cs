using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Notifications.Application.Delivery;
using Notifications.Application.Preferences;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Mail;
using Notifications.Infrastructure.Sms;
using Shouldly;
using Xunit;
using SmsRegistration = Notifications.Infrastructure.Sms.DependencyInjection;

namespace Notifications.Worker.Tests;

/// <summary>ADR-270's start-up rules for the provider, and its hop as §9.7's rules ask.</summary>
public sealed class SmsRegistrationTests
{
    private const string Provider = "https://sms.example.invalid/connector";

    private const string Fallback = "https://fallback.example.invalid/";

    [Fact]
    public void A_deployment_that_names_no_provider_starts_and_owes_no_sms_notice()
    {
        using ServiceProvider provider = SmsSettings.Registered(Environments.Production, []).BuildServiceProvider();

        DeliveryChannels channels = provider.GetRequiredService<DeliveryChannels>();
        channels.Sms.ShouldBeFalse();
        channels.All.ShouldBe([ConsentVocabulary.Email]);
        provider.GetService<ISmsChannel>().ShouldBeNull();
        provider.GetRequiredService<SmsBreaker>().Park.IsOpen.ShouldBeFalse("the send pass asks it all the same");
    }

    [Fact]
    public void A_named_and_keyed_provider_is_a_channel_outside_development_over_https()
    {
        using ServiceProvider provider =
            SmsSettings.Registered(Environments.Production, SmsSettings.At(Provider)).BuildServiceProvider();

        provider.GetRequiredService<DeliveryChannels>().All.ShouldBe([ConsentVocabulary.Email, ConsentVocabulary.Sms]);
        provider.GetRequiredService<ISmsChannel>().ShouldNotBeNull();
        provider.GetRequiredService<IHttpClientFactory>().CreateClient(SmsHop.ClientName).BaseAddress
            .ShouldBe(new Uri(Provider + "/"), "a connector under a path keeps it");
    }

    [Theory]
    [InlineData("http://sms.example.invalid/", "plain HTTP outside Development")]
    [InlineData("sms.example.invalid", "is not an absolute HTTP(S) address")]
    [InlineData("ftp://sms.example.invalid/", "is not an absolute HTTP(S) address")]
    [InlineData("https://user:hunter2@sms.example.invalid/", "carries user information")]
    [InlineData("https://sms.example.invalid/?k=hunter2", "a query")]
    [InlineData("https://sms.example.invalid/#hunter2", "a fragment")]
    public void An_address_the_host_cannot_use_stops_it_and_is_not_echoed(string address, string message)
    {
        InvalidOperationException refused = Should.Throw<InvalidOperationException>(() =>
            SmsSettings.Registered(Environments.Production, SmsSettings.At(address)));

        refused.Message.ShouldContain(SmsRegistration.BaseUrlKey);
        refused.Message.ShouldContain(message);
        refused.Message.ShouldNotContain("hunter2", Case.Sensitive, "a failed start is logged");
    }

    [Theory]
    [InlineData(SmsRegistration.BaseUrlKey)]
    [InlineData(SmsRegistration.ApiKeyKey)]
    public void Half_a_setting_stops_the_host_rather_than_leaving_the_channel_out(string missing)
    {
        Dictionary<string, string?> settings = SmsSettings.At(Provider);
        settings[missing] = " ";

        Should
            .Throw<InvalidOperationException>(() => SmsSettings.Registered(Environments.Production, settings))
            .Message.ShouldContain("together or not at all");
    }

    [Fact]
    public void A_second_provider_is_a_keyed_channel_on_its_own_client_and_breaker()
    {
        using ServiceProvider provider = SmsSettings
            .Registered(Environments.Production, SmsSettings.At(Provider, Fallback))
            .BuildServiceProvider();

        provider.GetRequiredKeyedService<ISmsChannel>(SmsHop.FallbackClientName).ShouldNotBeNull();
        provider.GetRequiredService<IHttpClientFactory>().CreateClient(SmsHop.FallbackClientName).BaseAddress
            .ShouldBe(new Uri(Fallback));
        provider.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>()
            .Get(SmsHop.FallbackResilienceOptionsName).TotalRequestTimeout.Timeout
            .ShouldBe(SmsHop.TotalRequestTimeout, "the second runs on the first's budget");
        provider.GetRequiredService<DeliveryChannels>().All.ShouldBe([ConsentVocabulary.Email, ConsentVocabulary.Sms]);
    }

    [Fact]
    public void A_deployment_with_one_provider_has_no_second_to_fall_back_to()
    {
        using ServiceProvider provider =
            SmsSettings.Registered(Environments.Production, SmsSettings.At(Provider)).BuildServiceProvider();

        provider.GetKeyedService<ISmsChannel>(SmsHop.FallbackClientName).ShouldBeNull();
    }

    [Theory]
    [InlineData("", "names no first or the same one")]
    [InlineData(Provider, "names no first or the same one")]
    [InlineData(Provider + "/", "names no first or the same one")]
    public void A_second_provider_with_no_first_or_the_first_again_stops_the_host(string first, string message)
    {
        Dictionary<string, string?> settings = SmsSettings.At(first, first.Length == 0 ? Fallback : first);
        if (first.Length == 0)
            settings[SmsRegistration.ApiKeyKey] = null;

        Should
            .Throw<InvalidOperationException>(() => SmsSettings.Registered(Environments.Production, settings))
            .Message.ShouldContain(message);
    }

    [Theory]
    [InlineData(SmsRegistration.FallbackBaseUrlKey)]
    [InlineData(SmsRegistration.FallbackApiKeyKey)]
    public void Half_the_second_provider_s_setting_stops_the_host(string missing)
    {
        Dictionary<string, string?> settings = SmsSettings.At(Provider, Fallback);
        settings[missing] = " ";

        Should
            .Throw<InvalidOperationException>(() => SmsSettings.Registered(Environments.Production, settings))
            .Message.ShouldContain("together or not at all");
    }

    [Fact]
    public void A_second_provider_over_plain_http_stops_the_host_outside_development()
    {
        Should
            .Throw<InvalidOperationException>(() => SmsSettings.Registered(
                Environments.Production,
                SmsSettings.At(Provider, "http://fallback.example.invalid/")))
            .Message.ShouldContain(SmsRegistration.FallbackBaseUrlKey);
    }

    [Fact]
    public void The_pipeline_runs_on_the_hop_s_budget_and_its_worst_case_fits_the_total()
    {
        using ServiceProvider provider =
            SmsSettings.Registered(Environments.Production, SmsSettings.At(Provider)).BuildServiceProvider();

        HttpStandardResilienceOptions built = provider
            .GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>()
            .Get(SmsHop.ResilienceOptionsName);

        built.TotalRequestTimeout.Timeout.ShouldBe(SmsHop.TotalRequestTimeout);
        built.AttemptTimeout.Timeout.ShouldBe(SmsHop.AttemptTimeout);
        built.Retry.MaxRetryAttempts.ShouldBe(SmsHop.MaxRetryAttempts);
        built.Retry.ShouldRetryAfterHeader.ShouldBeFalse();
        built.CircuitBreaker.BreakDuration.ShouldBe(SmsHop.CircuitBreakerBreakDuration);

        TimeSpan worst = (SmsHop.AttemptTimeout * (SmsHop.MaxRetryAttempts + 1)) +
            (SmsHop.MaxRetryDelay * SmsHop.MaxRetryAttempts);
        worst.ShouldBeLessThanOrEqualTo(
            SmsHop.TotalRequestTimeout,
            "or the total cancels an attempt the budget promised");
        (MailHop.SendTick * SmsHop.CircuitBreakerMinimumThroughput).ShouldBeLessThan(
            SmsHop.CircuitBreakerSamplingDuration,
            "one unretried fault a tick must still open the breaker");
    }

    [Fact]
    public void The_simulator_s_slow_number_outlasts_an_attempt()
    {
        string slow = File.ReadAllText(Path.Combine(
            RepositoryRoot.Locate(),
            "deploy",
            "compose",
            "sms-simulator",
            "mappings",
            "slow.json"));
        string delay = slow.Split("\"Delay\":")[1].TrimEnd().TrimEnd('}').Split('}')[0].Trim();

        TimeSpan.FromMilliseconds(int.Parse(delay, CultureInfo.InvariantCulture))
            .ShouldBeGreaterThan(SmsHop.AttemptTimeout);
    }
}
