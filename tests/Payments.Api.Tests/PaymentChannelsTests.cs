using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Payments.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure.Provider;
using Payments.TestSupport;
using Polly.CircuitBreaker;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-234's registration: channels by name, each validated at start and each with its own pipeline.</summary>
public sealed class PaymentChannelsTests : IDisposable
{
    private static readonly Guid Order = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

    private readonly WireMockServer _first = Loopback();
    private readonly WireMockServer _second = Loopback();

    public void Dispose()
    {
        _first.Dispose();
        _second.Dispose();
    }

    [Fact]
    public void A_host_with_no_channels_refuses_to_start()
    {
        Refusal(new() { ["Payments:DefaultChannel"] = "default" }).ShouldContain("Payments:Channels");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other")]
    public void A_default_channel_that_is_not_configured_refuses_to_start(string? chosen)
    {
        Dictionary<string, string?> settings = Channel("default", "https://psp.example/");
        settings["Payments:DefaultChannel"] = chosen;

        Refusal(settings).ShouldContain("Payments:DefaultChannel");
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a b")]
    [InlineData("..")]
    [InlineData("канал")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_channel_name_outside_the_plain_set_refuses_to_start(string name)
    {
        Dictionary<string, string?> settings = Channel(name, "https://psp.example/");
        settings["Payments:DefaultChannel"] = name;

        string message = Refusal(settings);

        message.ShouldContain("letters, digits");
        message.ShouldNotContain(name, Case.Sensitive, "a refused name is not echoed into a start-up log");
    }

    [Fact]
    public void Each_channel_is_held_to_the_address_and_key_rules_under_its_own_keys()
    {
        Dictionary<string, string?> plain = Channel("default", "https://psp.example/");
        Merge(plain, Channel("second", "http://psp.example/"));
        Refusal(plain, Environments.Production).ShouldContain("Payments:Channels:second:BaseUrl");

        Dictionary<string, string?> keyless = Channel("default", "https://psp.example/");
        Merge(keyless, Channel("second", "https://psp.example/", apiKey: " "));
        Refusal(keyless).ShouldContain("Payments:Channels:second:ApiKey");
    }

    [Fact]
    public void The_retired_keys_are_refused_with_the_names_that_replaced_them()
    {
        Dictionary<string, string?> settings = Channel("default", "https://psp.example/");
        settings["PaymentProvider:BaseUrl"] = "https://psp.example/";

        string message = Refusal(settings);

        message.ShouldContain("Payments:Channels:default:BaseUrl");
        message.ShouldContain("Payments:DefaultChannel");
    }

    [Fact]
    public void An_unknown_channel_is_refused_by_name_and_never_answered_by_the_default()
    {
        using ServiceProvider services = Build(Channel("default", _first.Urls[0]));
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();

        channels.Default.ShouldBe("default");
        Should.Throw<UnknownPaymentChannelException>(() => channels.For("removed")).Channel.ShouldBe("removed");
    }

    [Fact]
    public void The_offered_channels_are_listed_by_name_with_what_is_paid_on_delivery()
    {
        Dictionary<string, string?> settings = OnDelivery("cash");
        Merge(settings, Channel("default", _first.Urls[0]));
        using ServiceProvider services = Build(settings);

        services.GetRequiredService<IPaymentChannels>().Offered
            .ShouldBe([new PaymentChannel("cash", true), new PaymentChannel("default", false)]);
    }

    [Fact]
    public async Task A_channel_that_is_not_offered_is_left_out_and_still_called()
    {
        Approves(_second, "psp_second");
        Dictionary<string, string?> settings = Channel("default", _first.Urls[0]);
        Merge(settings, Channel("retiring", _second.Urls[0]));
        settings["Payments:Channels:default:Offered"] = "true";
        settings["Payments:Channels:retiring:Offered"] = "false";
        using ServiceProvider services = Build(settings);
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();

        channels.Offered.ShouldBe([new PaymentChannel("default", false)]);
        channels.Offers("default").ShouldBeTrue();
        channels.Offers("retiring").ShouldBeFalse();
        channels.Offers("nobody").ShouldBeFalse();
        channels.Holds("retiring").ShouldBeTrue("its notifications and open payments are still its own");
        (await channels.For("retiring").StartAsync(Start(), TestContext.Current.CancellationToken))
            .ShouldBe(new StartResult.Authorised("psp_second"));
    }

    [Fact]
    public void A_default_channel_that_is_not_offered_refuses_to_start()
    {
        Dictionary<string, string?> settings = Channel("default", "https://psp.example/");
        settings["Payments:Channels:default:Offered"] = "false";

        string message = Refusal(settings);

        message.ShouldContain("Payments:Channels:default:Offered");
        message.ShouldContain("Payments:DefaultChannel");
    }

    [Theory]
    [InlineData("card")]
    [InlineData("cash")]
    public void An_offered_setting_that_is_no_boolean_refuses_to_start(string name)
    {
        Dictionary<string, string?> settings = Channel("default", "https://psp.example/");
        Merge(settings, name == "cash" ? OnDelivery(name) : Channel(name, "https://psp.example/"));
        settings[$"Payments:Channels:{name}:Offered"] = "no";

        Refusal(settings).ShouldContain($"Payments:Channels:{name}:Offered");
    }

    [Fact]
    public async Task Each_channel_calls_its_own_address_with_its_own_key()
    {
        Approves(_first, "psp_first");
        Approves(_second, "psp_second");
        Dictionary<string, string?> settings = Channel("default", _first.Urls[0], apiKey: "key-one");
        Merge(settings, Channel("second", _second.Urls[0], apiKey: "key-two"));
        using ServiceProvider services = Build(settings);
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();

        StartResult first = await channels.For("default").StartAsync(Start(), TestContext.Current.CancellationToken);
        StartResult second = await channels.For("second").StartAsync(Start(), TestContext.Current.CancellationToken);

        first.ShouldBe(new StartResult.Authorised("psp_first"));
        second.ShouldBe(new StartResult.Authorised("psp_second"));
        Credential(_first).ShouldBe("Bearer key-one");
        Credential(_second).ShouldBe("Bearer key-two");
    }

    [Fact]
    public async Task One_channels_open_circuit_leaves_the_other_channel_answering()
    {
        _first.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(503));
        Approves(_second, "psp_second");
        Dictionary<string, string?> settings = Channel("default", _first.Urls[0]);
        Merge(settings, Channel("second", _second.Urls[0]));
        using ServiceProvider services = Build(settings);
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Each call is the first attempt and its retries, so two calls pass the breaker's minimum throughput.
        for (int call = 0; call < 2; call++)
        {
            await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
                channels.For("default").StartAsync(Start(), ct));
        }

        int sentBefore = _first.LogEntries.Count;
        PaymentProviderUnavailableException refused = await Should.ThrowAsync<PaymentProviderUnavailableException>(
            () => channels.For("default").StartAsync(Start(), ct));

        refused.ShouldBeOfType<PaymentChannelCircuitOpenException>().Channel.ShouldBe("default");
        refused.InnerException.ShouldBeOfType<BrokenCircuitException>();
        _first.LogEntries.Count.ShouldBe(sentBefore, "an open circuit sends nothing");
        (await channels.For("second").StartAsync(Start(), ct)).ShouldBe(new StartResult.Authorised("psp_second"));
    }

    [Fact]
    public async Task A_refused_key_opens_its_channels_circuit_as_an_outage_does()
    {
        _first.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(401));
        using ServiceProvider services = Build(Channel("default", _first.Urls[0]));
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        // A 401 is not retried inside the hop, so each call is one attempt towards the breaker's throughput.
        for (int call = 0; call < ProviderHop.CircuitBreakerMinimumThroughput; call++)
        {
            PaymentProviderUnavailableException refused = await Should.ThrowAsync<PaymentProviderUnavailableException>(
                () => channels.For("default").StartAsync(Start(), ct));
            refused.ShouldNotBeOfType<PaymentChannelCircuitOpenException>();
        }

        int sentBefore = _first.LogEntries.Count;

        await Should.ThrowAsync<PaymentChannelCircuitOpenException>(() =>
            channels.For("default").StartAsync(Start(), ct));
        _first.LogEntries.Count.ShouldBe(sentBefore, "an open circuit sends nothing");
    }

    [Fact]
    public async Task A_channel_collected_on_delivery_is_its_kind_and_its_secret_and_dials_nobody()
    {
        Dictionary<string, string?> settings = Channel("default", "https://psp.example/");
        Merge(settings, OnDelivery("cash"));
        using ServiceProvider services = Build(settings, Environments.Production);
        IPaymentProvider cash = services.GetRequiredService<IPaymentChannels>().For("cash");
        CancellationToken ct = TestContext.Current.CancellationToken;

        (await cash.StartAsync(Start(), ct)).ShouldBe(new StartResult.OnDelivery(Order.ToString()));
        (await cash.FindAsync("start:1", ct)).ShouldBeNull("nothing is ever held for a payment with no answer");
        (await cash.RefundAsync(new RefundRequest(Order, "ord_1", 1m, "EUR", "goodwill"), ct))
            .ShouldBe(new RefundResult.AwaitingReport());
    }

    [Fact]
    public async Task A_channel_collected_on_delivery_faults_rather_than_act_on_a_payment_it_never_held()
    {
        // A channel's name whose kind changed under its open payments: an answer here would lose a provider's hold.
        using ServiceProvider services = Build(OnDelivery("default"));
        IPaymentProvider cash = services.GetRequiredService<IPaymentChannels>().For("default");
        CancellationToken ct = TestContext.Current.CancellationToken;

        await Should.ThrowAsync<PaymentMismatchException>(() => cash.VoidAsync(
            new VoidRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_1"),
            ct));
        await Should.ThrowAsync<PaymentMismatchException>(() => cash.GetAsync("psp_1", ct));
        await Should.ThrowAsync<PaymentMismatchException>(
            () => cash.CaptureAsync(
                new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_1", 1m, "EUR"),
                ct));
    }

    [Theory]
    [InlineData("OnDelivery")]
    [InlineData("card")]
    public void A_kind_that_is_not_the_one_there_is_refuses_to_start(string kind)
    {
        Dictionary<string, string?> settings = OnDelivery("default");
        settings["Payments:Channels:default:Kind"] = kind;

        string message = Refusal(settings);

        message.ShouldContain("Payments:Channels:default:Kind");
        message.ShouldNotContain($"'{kind}'");
    }

    [Theory]
    [InlineData("BaseUrl")]
    [InlineData("ApiKey")]
    [InlineData("ReturnUrl")]
    [InlineData("Description")]
    [InlineData("Locale")]
    public void A_channel_collected_on_delivery_states_nothing_of_a_provider(string key)
    {
        Dictionary<string, string?> settings = OnDelivery("default");
        settings[$"Payments:Channels:default:{key}"] = "stated";

        Refusal(settings).ShouldContain($"Payments:Channels:default:{key}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void A_channel_collected_on_delivery_with_nothing_to_sign_its_reports_refuses_to_start(string? value)
    {
        Dictionary<string, string?> settings = OnDelivery("default");
        settings["Payments:Channels:default:NotificationSecret"] = value;

        Refusal(settings).ShouldContain("Payments:Channels:default:NotificationSecret");
    }

    private static Dictionary<string, string?> OnDelivery(string name) =>
        new()
        {
            ["Payments:DefaultChannel"] = "default",
            [$"Payments:Channels:{name}:Kind"] = "on-delivery",
            [$"Payments:Channels:{name}:NotificationSecret"] = PaymentsApiFactory.LocalNotificationSecret
        };

    // Loopback only: the default binds every interface, which a workstation's firewall stops to ask about.
    internal static WireMockServer Loopback() =>
        WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

    private static string Credential(WireMockServer server) =>
        server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Headers!["Authorization"].ShouldHaveSingleItem();

    private static StartRequest Start() =>
        new(PaymentIntentId.First(new OrderId(Order)).Key, Order, Guid.CreateVersion7(), 42.10m, "EUR");

    private static void Approves(WireMockServer server, string reference) =>
        server
            .Given(Request.Create().UsingPost())
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBody($"{{\"status\":\"authorised\",\"reference\":\"{reference}\"}}"));

    internal static Dictionary<string, string?> Channel(
        string name,
        string baseUrl,
        string apiKey = PaymentsApiFactory.LocalProviderApiKey) =>
        new()
        {
            ["Payments:DefaultChannel"] = "default",
            [$"Payments:Channels:{name}:BaseUrl"] = baseUrl,
            [$"Payments:Channels:{name}:ApiKey"] = apiKey
        };

    internal static void Merge(Dictionary<string, string?> into, Dictionary<string, string?> from)
    {
        foreach ((string key, string? value) in from)
            into[key] = value;
    }

    private static string Refusal(Dictionary<string, string?> settings, string environment = "Development") =>
        Should.Throw<InvalidOperationException>(() => Build(settings, environment).Dispose()).Message;

    internal static ServiceProvider Build(Dictionary<string, string?> settings, string environment = "Development")
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        ServiceCollection services = new();
        services.AddMetrics();
        services.AddPaymentChannels(configuration, new Environment(environment));

        // No test here is about a deadline, and a starved server past one is asked again and counted (§9.7). The
        // generators, as Timeout is range-checked.
        services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
        {
            options.AttemptTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
            options.TotalRequestTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
        });
        return services.BuildServiceProvider();
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string ApplicationName { get; set; } = "Payments.Api.Tests";

        public string EnvironmentName { get; set; } = name;

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
