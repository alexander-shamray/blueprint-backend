using Common.TestSupport;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Contracts.Payments.V1;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Payments.Application;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure.Provider;
using Payments.TestSupport;
using Polly.CircuitBreaker;
using Shouldly;
using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;
using ProviderRegistration = Payments.Infrastructure.Provider.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>The adapter over an in-process server loading the simulator's mappings, the file Compose runs.</summary>
public sealed class HttpPaymentProviderTests : IClassFixture<HttpPaymentProviderTests.ProviderHost>
{
    private const string UnreachableSql =
        "Server=sql.invalid;Database=Payments;User Id=x;Password=x;TrustServerCertificate=true";

    private const string UnreachableRabbit = "amqp://payments-svc:x@rabbit.invalid:5672";

    /// <summary>Shared by the class, since a host over an unreachable broker is slow to stop.</summary>
    public sealed class ProviderHost : IDisposable
    {
        public ProviderHost()
        {
            // Loopback, not every interface, which a workstation firewall stops to ask about.
            Server = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
            Factory = new PaymentsApiFactory(UnreachableSql, UnreachableRabbit, Server.Urls[0] + "/");
            Patient = new PatientFactory(Server.Urls[0] + "/");
        }

        public WireMockServer Server { get; }

        public PaymentsApiFactory Factory { get; }

        /// <summary>A second host over the same server, built only when a test first reads its services.</summary>
        public PaymentsApiFactory Patient { get; }

        public void Dispose()
        {
            Patient.Dispose();
            Factory.Dispose();
            Server.Stop();
        }
    }

    private readonly WireMockServer _server;
    private readonly PaymentsApiFactory _patient;

    public HttpPaymentProviderTests(ProviderHost host)
    {
        _server = host.Server;
        _patient = host.Patient;

        // Each test starts from the simulator's files alone: no stub another
        // test added, and no request it made.
        _server.ResetLogEntries();
        _server.ResetMappings();
        _server.ReadStaticMappings(SimulatorMappings.Directory());
    }

    // Patient, since on an impatient host a slow answer is timed out and retried.
    private IPaymentProvider Provider() => Provider(_patient);

    private static IPaymentProvider Provider(PaymentsApiFactory factory) =>
        factory.Services.GetRequiredService<IPaymentChannels>().For(PaymentsApiFactory.Channel);

    /// <summary>A host of its own: a stall is logged only when its delay ends, and faults fill its breaker.</summary>
    private static ProviderHost OwnHost()
    {
        ProviderHost own = new();
        own.Server.ReadStaticMappings(SimulatorMappings.Directory());
        return own;
    }

    private static string StallMapping() => Path.Combine(SimulatorMappings.Directory(), "start-stalled.json");

    /// <summary>The simulator's stall cut to just past one attempt, so a stop does not wait it out.</summary>
    private static void ShortenTheStall(WireMockServer server)
    {
        JsonNode stall = JsonNode.Parse(File.ReadAllText(StallMapping()))!;
        stall["Response"]!["Delay"] = (int)(ProviderHop.AttemptTimeout + TimeSpan.FromSeconds(1)).TotalMilliseconds;
        server.WithMapping(stall.ToJsonString());
    }

    /// <summary>A host whose provider times out no attempt, since a timed-out attempt is retried and counted.</summary>
    private sealed class PatientFactory(string providerBaseUrl)
        : PaymentsApiFactory(UnreachableSql, UnreachableRabbit, providerBaseUrl)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            // The generator, as Timeout is range-checked: Polly applies no timeout for a non-positive span,
            // and the total still bounds the call.
            builder.ConfigureTestServices(services =>
                services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
                    options.AttemptTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan)));
        }
    }

    private static StartRequest Authorisation(decimal amount, OrderId? order = null)
    {
        PaymentIntentId payment = PaymentIntentId.First(order ?? OrderId.New());
        return new StartRequest(payment.Key, payment.Order.Value, Guid.CreateVersion7(), amount, "EUR");
    }

    private int Calls(string path) => Calls(_server, path);

    private static int Calls(WireMockServer server, string path) =>
        server.LogEntries.Count(e => e.RequestMessage!.Path == path);

    // This host's meter, never one matched by name, since a MeterListener is process-wide.
    private UnavailableCount CountUnavailable() => CountUnavailable(_patient);

    private static UnavailableCount CountUnavailable(PaymentsApiFactory factory)
    {
        factory.Services.GetRequiredService<ProviderMetrics>();
        Meter mine = factory.Services.GetRequiredService<IMeterFactory>().Create(ProviderMetrics.MeterName);
        UnavailableCount count = new(mine);
        count.Enabled.ShouldBeTrue("no counter on this host's meter was enabled, so a zero would prove nothing");
        return count;
    }

    private sealed class UnavailableCount : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _counted;

        public UnavailableCount(Meter mine)
        {
            _listener.InstrumentPublished = (instrument, l) =>
            {
                if (ReferenceEquals(instrument.Meter, mine) && instrument.Name == "payments.provider.unavailable")
                {
                    l.EnableMeasurementEvents(instrument);
                    Enabled = true;
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref _counted, value));
            _listener.Start();
        }

        public bool Enabled { get; private set; }

        public long Value => Interlocked.Read(ref _counted);

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public async Task An_ordinary_amount_is_authorised_and_a_replay_of_the_key_answers_the_same_reference()
    {
        OrderId order = OrderId.New();
        CancellationToken ct = TestContext.Current.CancellationToken;

        // The same request twice, payer included: a replay repeats the figures,
        // and a key reused with different ones is the provider's 409.
        StartRequest request = Authorisation(42.10m, order);
        StartResult first = await Provider().StartAsync(request, ct);
        StartResult second = await Provider().StartAsync(request, ct);

        StartResult.Authorised authorised = first.ShouldBeOfType<StartResult.Authorised>();
        authorised.Reference.ShouldBe($"psp_start:{order.Value}");
        second.ShouldBe(first, "section 4: a unit retried after the provider answered receives the same answer");
        _server.LogEntries.ShouldAllBe(e =>
            e.RequestMessage!.Headers!["Idempotency-Key"].Single() == $"start:{order.Value}");

        // The simulator ignores the credential, so only this fails if the adapter stops sending it.
        string configured = _patient.Services
            .GetRequiredService<IConfiguration>()[ProviderRegistration.ApiKeyKey(PaymentsApiFactory.Channel)]!;
        _server.LogEntries.ShouldAllBe(e =>
            e.RequestMessage!.Headers!["Authorization"].Single() == $"Bearer {configured}");
    }

    [Fact]
    public async Task The_start_body_carries_the_order_the_payer_and_the_money_and_nothing_else()
    {
        // The simulator matches on the amount alone, so only this reads the other fields of the wire format off
        // the request the adapter sent. A channel that configures nothing more sends no empty member for it.
        Guid payer = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();

        await Provider().StartAsync(
            new StartRequest(PaymentIntentId.First(new OrderId(order)).Key, order, payer, 42.10m, "EUR"),
            TestContext.Current.CancellationToken);

        using JsonDocument sent = JsonDocument.Parse(_server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!);
        sent.RootElement
            .EnumerateObject()
            .Select(p => p.Name)
            .ShouldBe(["orderId", "payerId", "amountMinor", "currency"], ignoreOrder: true);
        sent.RootElement.GetProperty("orderId").GetGuid().ShouldBe(order);
        sent.RootElement.GetProperty("amountMinor").GetInt64().ShouldBe(4210);
        sent.RootElement.GetProperty("currency").GetString().ShouldBe("EUR");
        sent.RootElement.GetProperty("payerId").GetGuid().ShouldBe(payer);
    }

    [Theory]
    [InlineData(1500, "JPY", 1500)]
    [InlineData(1.234, "KWD", 1234)]
    public async Task The_minor_amount_takes_its_exponent_from_the_currency(
        decimal amount,
        string currency,
        long minor)
    {
        // ADR-067: a yen is its own minor unit and a dinar has a thousand, so a factor of a hundred overcharges one
        // and refuses the other.
        await Provider().StartAsync(
            Authorisation(amount) with { Currency = currency },
            TestContext.Current.CancellationToken);

        using JsonDocument sent = JsonDocument.Parse(_server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!);
        sent.RootElement.GetProperty("amountMinor").GetInt64().ShouldBe(minor);
        sent.RootElement.GetProperty("currency").GetString().ShouldBe(currency);
    }

    [Theory]
    [InlineData(10.01, "card_declined")]
    [InlineData(0.01, "card_declined")]
    [InlineData(10.02, "insufficient_funds")]
    [InlineData(0.02, "insufficient_funds")]
    public async Task A_scripted_decline_is_a_decline_with_the_providers_code(decimal amount, string code)
    {
        StartResult result =
            await Provider().StartAsync(Authorisation(amount), TestContext.Current.CancellationToken);

        result.ShouldBe(new StartResult.Declined(code));
        Calls("/v2/payments").ShouldBe(1, "a decline is an answer, and the pipeline does not retry a 402");
    }

    [Fact]
    public async Task A_503_is_retried_in_the_client_then_thrown_as_unavailable_and_counted_per_attempt()
    {
        using ProviderHost own = OwnHost();
        using UnavailableCount counted = CountUnavailable(own.Factory);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider(own.Factory).StartAsync(Authorisation(10.05m), TestContext.Current.CancellationToken));

        Calls(own.Server, "/v2/payments").ShouldBe(ProviderHop.MaxRetryAttempts + 1);
        counted.Value.ShouldBe(ProviderHop.MaxRetryAttempts + 1, "one per failing attempt, not one per call");
    }

    [Fact]
    public async Task A_long_retry_after_does_not_spend_the_budget_the_retries_are_owed()
    {
        // A provider's Retry-After replaces the bounded backoff, and nothing
        // caps it at ProviderHop.MaxRetryDelay; honoured, one long header
        // spends the total before the retries the budget test counts on.
        using ProviderHost own = OwnHost();
        own.Server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(503).WithHeader("Retry-After", "60"));

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider(own.Factory).StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        Calls(own.Server, "/v2/payments").ShouldBe(ProviderHop.MaxRetryAttempts + 1);
    }

    [Fact]
    public async Task A_refused_connection_is_retried_then_thrown_as_unavailable_and_counted_per_attempt()
    {
        // A refused connection is counted by the attempt handler's own branch, so the provider is a closed port.
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int closed = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using PaymentsApiFactory factory = new(UnreachableSql, UnreachableRabbit, $"http://127.0.0.1:{closed}/");
        using UnavailableCount counted = CountUnavailable(factory);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            factory.Services
                .CreateScope().ServiceProvider
                .GetRequiredService<IPaymentChannels>().For(PaymentsApiFactory.Channel)
                .StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(ProviderHop.MaxRetryAttempts + 1, "one per refused attempt, not one per call");
    }

    [Fact]
    public async Task An_answer_larger_than_the_bound_is_read_inside_the_attempt_so_it_is_retried_and_counted()
    {
        // Read after the pipeline, an oversized body would fail once, uncounted;
        // read inside each attempt, it is a transport fault like any other.
        string padding = new('x', ProviderHop.MaxAnswerBytes);
        using ProviderHost own = OwnHost();
        own.Server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBody($"{{\"status\":\"authorised\",\"reference\":\"psp_x\",\"padding\":\"{padding}\"}}"));
        using UnavailableCount counted = CountUnavailable(own.Factory);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider(own.Factory).StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        Calls(own.Server, "/v2/payments").ShouldBe(ProviderHop.MaxRetryAttempts + 1);
        counted.Value.ShouldBe(ProviderHop.MaxRetryAttempts + 1);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    public async Task A_timeout_or_throttle_status_is_retried_then_thrown_as_unavailable(int status)
    {
        // Stubbed, since the simulator scripts neither status the translation table names.
        using ProviderHost own = OwnHost();
        own.Server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status));

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider(own.Factory).StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        Calls(own.Server, "/v2/payments")
            .ShouldBe(ProviderHop.MaxRetryAttempts + 1, "the pipeline retries both, as it does a 503");
    }

    [Fact]
    public async Task An_open_circuit_makes_no_call_at_all()
    {
        // The breaker sits inside the retry, so one call is MaxRetryAttempts + 1 attempts toward the throughput. Each
        // call that reaches the stub logs a request, so this many suffice, and a call that logs none fails the count.
        using ProviderHost own = OwnHost();
        CancellationToken ct = TestContext.Current.CancellationToken;
        int needed = ProviderHop.CircuitBreakerMinimumThroughput;

        for (int call = 0; call < needed && Calls(own.Server, "/v2/payments") < needed; call++)
        {
            await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
                Provider(own.Factory).StartAsync(Authorisation(10.05m), ct));
        }

        Calls(own.Server, "/v2/payments").ShouldBeGreaterThanOrEqualTo(needed, "every call reached the provider");
        int before = Calls(own.Server, "/v2/payments");

        PaymentProviderUnavailableException refused = await Should.ThrowAsync<PaymentProviderUnavailableException>(
            () => Provider(own.Factory).StartAsync(Authorisation(42.10m), ct));

        // Once open, it refuses without a request leaving this process, even for an amount the provider approves.
        Calls(own.Server, "/v2/payments").ShouldBe(before);
        refused.InnerException.ShouldBeAssignableTo<BrokenCircuitException>();
    }

    [Fact]
    public void One_orders_own_calls_reach_the_breakers_throughput_inside_its_window()
    {
        // A saga sends one order at a time, so the consumer's retries of that order must open it by themselves.
        int calls = (int)Math.Ceiling(
            (double)ProviderHop.CircuitBreakerMinimumThroughput / (ProviderHop.MaxRetryAttempts + 1));

        (ProviderHop.TotalRequestTimeout * calls).ShouldBeLessThan(
            ProviderHop.CircuitBreakerSamplingDuration,
            "a breaker whose throughput one order's back-to-back calls cannot fill never opens at saga pace");
        ProviderHop.CircuitBreakerSamplingDuration.ShouldBeGreaterThanOrEqualTo(
            ProviderHop.AttemptTimeout * 2,
            "the standard handler's options validation refuses a shorter window at start");
    }

    [Theory]
    [InlineData(1001, 402)]
    [InlineData(1002, 402)]
    [InlineData(1005, 503)]
    [InlineData(1011, 201)]
    public async Task The_simulator_scripts_an_amount_however_its_json_is_spaced(long amountMinor, int expected)
    {
        // Straight at the simulator: a person probing it by hand sends spaced JSON.
        using HttpClient client = new() { BaseAddress = new Uri(_server.Urls[0]) };
        using StringContent body = new(
            $"{{ \"amountMinor\" : {amountMinor} , \"currency\" : \"EUR\" }}",
            System.Text.Encoding.UTF8,
            "application/json");

        using HttpResponseMessage response =
            await client.PostAsync("/v2/payments", body, TestContext.Current.CancellationToken);

        ((int)response.StatusCode).ShouldBe(expected);
    }

    [Theory]
    [InlineData(0.11)]
    [InlineData(0.21)]
    public async Task An_amount_ending_in_one_that_is_not_one_cent_is_approved(decimal amount)
    {
        (await Provider().StartAsync(Authorisation(amount), TestContext.Current.CancellationToken))
            .ShouldBeOfType<StartResult.Authorised>("only a minor amount ending 01, or exactly 1, is scripted");
    }

    [Fact]
    public async Task A_stalled_provider_is_unavailable_within_the_total_budget_and_its_timeouts_count()
    {
        using ProviderHost own = OwnHost();
        ShortenTheStall(own.Server);
        using UnavailableCount counted = CountUnavailable(own.Factory);
        DateTimeOffset started = DateTimeOffset.UtcNow;

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider(own.Factory).StartAsync(Authorisation(10.09m), TestContext.Current.CancellationToken));

        (DateTimeOffset.UtcNow - started).ShouldBeLessThan(ProviderHop.TotalRequestTimeout + TimeSpan.FromSeconds(2));
        counted.Value.ShouldBe(
            ProviderHop.MaxRetryAttempts + 1,
            "every attempt timed out, each the provider's, counted by OnTimeout");
    }

    [Fact]
    public void The_simulators_own_stall_outlasts_the_total_budget()
    {
        JsonNode stall = JsonNode.Parse(File.ReadAllText(StallMapping()))!;

        TimeSpan.FromMilliseconds((int)stall["Response"]!["Delay"]!).ShouldBeGreaterThan(
            ProviderHop.TotalRequestTimeout,
            "the tests shorten it, so only this keeps the file's stall one the adapter gives up on under Compose");
    }

    [Fact]
    public void Every_attempt_and_every_bounded_delay_fit_inside_the_total()
    {
        TimeSpan worst = ProviderHop.AttemptTimeout * (ProviderHop.MaxRetryAttempts + 1) +
            ProviderHop.MaxRetryDelay * ProviderHop.MaxRetryAttempts;

        worst.ShouldBeLessThan(
            ProviderHop.TotalRequestTimeout,
            "the Web.Bff's PricingHop argument: a total that cancels the last retry makes the retry count a fiction");
    }

    [Fact]
    public void An_ended_attempts_wait_outlasts_any_start_begun_before_it()
    {
        PaymentOrderRecord.StartInFlight.ShouldBe(TimeSpan.FromMinutes(1));
        PaymentOrderRecord.StartInFlight.ShouldBeGreaterThan(
            ProviderHop.TotalRequestTimeout * 2,
            "a Start that lands after the attempt was said to have ended holds money nothing is asked about");
    }

    [Fact]
    public async Task A_409_is_a_mismatch_and_is_not_retried()
    {
        // Stubbed here: a stateless simulator cannot know a key was used before.
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(409));

        await Should.ThrowAsync<PaymentMismatchException>(() =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));
        Calls("/v2/payments").ShouldBe(1);
    }

    [Theory]
    [InlineData(202, "{\"status\":\"voided\"}")]
    [InlineData(204, "")]
    [InlineData(200, "{\"status\":\"pending\"}")]
    [InlineData(200, "not json")]
    public async Task A_void_answered_with_anything_but_200_voided_is_not_a_void(int status, string body)
    {
        _server
            .Given(Request.Create().WithPath("/v2/payments/*/void").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body));
        using UnavailableCount counted = CountUnavailable();

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().VoidAsync(
                new VoidRequest(PaymentIntentId.First(new OrderId(Guid.CreateVersion7())).Key, "psp_ref"),
                TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "one attempt, answered with something that is not a void");
    }

    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed_and_is_unavailable(int status)
    {
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Location", "/elsewhere"));
        _server
            .Given(Request.Create().WithPath("/elsewhere").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBody("{\"status\":\"authorised\",\"reference\":\"psp_elsewhere\"}"));

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        Calls("/elsewhere").ShouldBe(0, "the payer and the amount go to the provider's address and nowhere else");
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    public async Task A_status_the_wire_format_does_not_define_is_unavailable_and_counted_once(int status)
    {
        // A 401 is a wrong key: not retried, and not a verdict either, so it is
        // exactly the failing provider the counter exists to show first.
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status));
        using UnavailableCount counted = CountUnavailable();

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        Calls("/v2/payments").ShouldBe(1);
        counted.Value.ShouldBe(1);
    }

    [Fact]
    public async Task A_void_goes_to_the_references_path_under_the_void_key()
    {
        OrderId order = OrderId.New();

        await Provider().VoidAsync(
            new VoidRequest(PaymentIntentId.First(order).Key, "psp_ref"),
            TestContext.Current.CancellationToken);

        ILogEntry call = _server.LogEntries.ShouldHaveSingleItem();
        call.RequestMessage!.Path.ShouldBe("/v2/payments/psp_ref/void");
        call.RequestMessage.Headers!["Idempotency-Key"].Single().ShouldBe($"void:{order.Value}");
    }

    [Fact]
    public async Task A_base_url_with_a_path_and_no_trailing_slash_keeps_its_path()
    {
        using PaymentsApiFactory factory = new(UnreachableSql, UnreachableRabbit, _server.Urls[0] + "/psp");
        _server
            .Given(Request.Create().WithPath("/psp/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBody("{\"status\":\"authorised\",\"reference\":\"psp_p\"}"));

        StartResult result = await factory.Services
            .CreateScope().ServiceProvider
            .GetRequiredService<IPaymentChannels>().For(PaymentsApiFactory.Channel)
            .StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken);

        result.ShouldBe(new StartResult.Authorised("psp_p"));
    }

    [Theory]
    [InlineData("http://psp.example/", false)]
    [InlineData("https://psp.example/", true)]
    public void Outside_development_only_an_https_provider_is_accepted(string address, bool starts)
    {
        using PaymentsApiFactory factory = new(UnreachableSql, UnreachableRabbit, address);
        using WebApplicationFactory<Program> production =
            factory.WithWebHostBuilder(b => b.UseEnvironment("Production").AcceptPlaintext("Payments", "RabbitMq"));

        if (starts)
        {
            production.Services.GetRequiredService<IPaymentChannels>().ShouldNotBeNull();
        }
        else
        {
            Should
                .Throw<InvalidOperationException>(() => production.Services)
                .Message.ShouldContain("plain HTTP outside Development");
        }
    }

    [Fact]
    public void A_missing_base_url_stops_the_host()
    {
        using PaymentsApiFactory factory = new(UnreachableSql, UnreachableRabbit, providerBaseUrl: "");

        Should
            .Throw<InvalidOperationException>(() => factory.Services)
            .Message.ShouldContain("Payments:Channels:default:BaseUrl");
    }

    [Theory]
    [InlineData("https://payer:not-the-key@psp.example/")]
    [InlineData("ftp://payer:not-the-key@psp.example/")]
    public void A_base_url_carrying_user_information_is_refused_without_echoing_it(string address)
    {
        using PaymentsApiFactory factory = new(UnreachableSql, UnreachableRabbit, address);

        string message = Should.Throw<InvalidOperationException>(() => factory.Services).Message;

        message.ShouldContain("Payments:Channels:default:BaseUrl");
        message.ShouldNotContain("not-the-key", Case.Insensitive, "a startup message is logged; a credential is not");
    }

    [Theory]
    [InlineData("https://psp.example/api?tenant=private-tenant")]
    [InlineData("https://psp.example/api#private-tenant")]
    public void A_base_url_with_a_query_or_fragment_is_refused_without_echoing_it(string address)
    {
        using PaymentsApiFactory factory = new(UnreachableSql, UnreachableRabbit, address);

        string message = Should.Throw<InvalidOperationException>(() => factory.Services).Message;

        message.ShouldContain("Payments:Channels:default:BaseUrl");
        message.ShouldNotContain("private-tenant", Case.Insensitive, "a query can carry what a log must not");
    }

    [Fact]
    public void A_missing_provider_key_stops_the_host()
    {
        using PaymentsApiFactory factory = new(
            UnreachableSql,
            UnreachableRabbit,
            _server.Urls[0] + "/",
            providerApiKey: " ");

        Should
            .Throw<InvalidOperationException>(() => factory.Services)
            .Message.ShouldContain(
                "Payments:Channels:default:ApiKey",
                Case.Sensitive,
                "§15.4 marks the key required; a host must not call a provider unauthenticated");
    }

    [Theory]
    [InlineData(201, "{\"status\":\"declined\",\"reference\":\"psp_x\"}")]
    [InlineData(201, "{\"status\":\"authorised\"}")]
    [InlineData(402, "{\"status\":\"declined\"}")]
    [InlineData(402, "{\"status\":\"authorised\",\"code\":\"card_declined\"}")]
    [InlineData(201, "not json")]
    [InlineData(201, "{\"status\":\"authorised\",\"reference\":\"   \"}")]
    [InlineData(201, "{\"status\":\"authorised\",\"reference\":\".\"}")]
    [InlineData(201, "{\"status\":\"authorised\",\"reference\":\"..\"}")]
    [InlineData(402, "{\"status\":\"declined\",\"code\":\" \"}")]
    public async Task A_body_that_contradicts_its_status_is_unavailable_never_a_verdict(int status, string body)
    {
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body));
        using UnavailableCount counted = CountUnavailable();

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "one attempt, answered with something that is not a verdict");
    }

    [Theory]
    [InlineData(PaymentLimits.MaxReferenceLength, true)]
    [InlineData(PaymentLimits.MaxReferenceLength + 1, false)]
    public async Task A_reference_longer_than_the_column_is_refused_before_it_is_recorded(int length, bool accepted)
    {
        string reference = new('r', length);
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBody($"{{\"status\":\"authorised\",\"reference\":\"{reference}\"}}"));

        Func<Task<StartResult>> call = () =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken);

        if (accepted)
            (await call()).ShouldBe(new StartResult.Authorised(reference));
        else
            await Should.ThrowAsync<PaymentProviderUnavailableException>(call);
    }

    [Theory]
    [InlineData(ProviderLimits.MaxReasonLength, true)]
    [InlineData(ProviderLimits.MaxReasonLength + 1, false)]
    public async Task A_decline_code_longer_than_the_column_is_refused_before_it_is_recorded(int length, bool accepted)
    {
        string code = new('c', length);
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(402)
                    .WithBody($"{{\"status\":\"declined\",\"code\":\"{code}\"}}"));

        Func<Task<StartResult>> call = () =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken);

        if (accepted)
            (await call()).ShouldBe(new StartResult.Declined(code));
        else
            await Should.ThrowAsync<PaymentProviderUnavailableException>(call);
    }

    [Theory]
    [InlineData(201, "{\"status\":\"authorised\",\"reference\":\"psp_\\r\\nforged\"}")]
    [InlineData(201, "{\"status\":\"authorised\",\"reference\":\"psp_\\u202Efer\"}")]
    [InlineData(402, "{\"status\":\"declined\",\"code\":\"card\\u0000declined\"}")]
    [InlineData(402, "{\"status\":\"declined\",\"code\":\"card\\u2028declined\"}")]
    public async Task A_reference_or_code_holding_a_control_or_bidi_character_is_refused_before_it_is_recorded(
        int status,
        string body)
    {
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body));
        using UnavailableCount counted = CountUnavailable();

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "a string that would forge a log line or a view is no verdict (ADR-084)");
    }

    [Fact]
    public async Task An_authorisation_in_a_charset_nobody_can_decode_is_unavailable_and_counted()
    {
        _server
            .Given(Request.Create().WithPath("/v2/payments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithHeader("Content-Type", "application/json; charset=bogus")
                    .WithBody("{\"status\":\"authorised\",\"reference\":\"psp_x\"}"));
        using UnavailableCount counted = CountUnavailable();

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().StartAsync(Authorisation(42.10m), TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "one attempt, answered with a body this adapter cannot read");
    }

    [Fact]
    public async Task A_void_in_a_charset_nobody_can_decode_is_unavailable_and_counted()
    {
        _server
            .Given(Request.Create().WithPath("/v2/payments/*/void").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json; charset=bogus")
                    .WithBody("{\"status\":\"voided\"}"));
        using UnavailableCount counted = CountUnavailable();

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider().VoidAsync(
                new VoidRequest(PaymentIntentId.First(new OrderId(Guid.CreateVersion7())).Key, "psp_ref"),
                TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "one attempt, answered with a body this adapter cannot read");
    }

    [Fact]
    public async Task The_callers_own_cancellation_is_not_counted_against_the_provider()
    {
        using UnavailableCount counted = CountUnavailable();
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() =>
            Provider().StartAsync(Authorisation(42.10m), cancelled.Token));

        counted.Value.ShouldBe(0, "a consume cancelled at shutdown is not a provider incident");
    }

    [Fact]
    public async Task A_cancellation_during_an_attempt_is_the_callers_and_is_not_counted()
    {
        using ProviderHost own = OwnHost();
        ShortenTheStall(own.Server);
        using UnavailableCount counted = CountUnavailable(own.Factory);
        using CancellationTokenSource cancelled = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancelled.CancelAfter(TimeSpan.FromSeconds(1));

        // The stalled script, so the cancellation lands inside an attempt,
        // where it and an attempt timeout arrive as the same exception.
        await Should.ThrowAsync<OperationCanceledException>(() =>
            Provider(own.Factory).StartAsync(Authorisation(10.09m), cancelled.Token));

        counted.Value.ShouldBe(0, "the caller cancelling mid-attempt is not a provider incident");
    }
}
