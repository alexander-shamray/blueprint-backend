using System.Diagnostics.Metrics;
using System.Text.Json;
using Common.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Pricing;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;
using PricingRegistration = Ordering.Infrastructure.Pricing.DependencyInjection;

namespace Ordering.Application.Tests;

/// <summary>The adapter over a real HTTP server loading the simulator's own mappings (§12.7, ADR-347).</summary>
public sealed class HttpPricingStepTests : IDisposable
{
    private const string Key = "not-a-real-key";

    private static readonly ProductId Cheese = new(Guid.CreateVersion7());

    private static readonly ProductId Lamp = new(Guid.CreateVersion7());

    private static readonly CustomerId Customer = new(Guid.CreateVersion7());

    // Loopback, not WireMock's default of every interface, which a workstation firewall stops to ask about.
    private readonly WireMockServer _server =
        WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

    private readonly ServiceProvider _provider;

    private readonly List<string?> _outcomes = [];

    private readonly List<string> _warnings = [];

    private readonly MeterListener _listener = new();

    private readonly Ledger _ledger = new();

    public HttpPricingStepTests()
    {
        _server.ReadStaticMappings(PricingSimulator.Mappings());
        _provider = Patient(External())
            .AddLogging(logging => logging.AddProvider(new Warnings(_warnings)))
            .BuildServiceProvider();

        // This provider's instrument alone, since another test's meter has the same name.
        PricingMetrics metrics = _provider.GetRequiredService<PricingMetrics>();
        IMeterFactory factory = _provider.GetRequiredService<IMeterFactory>();
        metrics.ShouldNotBeNull();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == PricingMetrics.MeterName && instrument.Meter.Scope == factory)
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>((_, _, tags, _) => _outcomes.Add((string?)tags[0].Value));
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _provider.Dispose();
        _server.Dispose();
    }

    [Theory]
    [InlineData("050000", 5)]
    [InlineData("SIM-REMOTE", 15)]
    public async Task A_charge_follows_the_destination(string postalCode, int amount)
    {
        PricingAnswer answer = (await QuoteAsync(Request(postalCode))).Value;

        answer.Charges.ShouldBe([new PricedCharge(ChargeKind.Delivery, Money.Of(amount, "EUR"), null)]);
        answer.Discounts.ShouldBeEmpty();
        _outcomes.ShouldBe([PricingMetrics.Quoted]);
    }

    [Theory]
    [InlineData("SIM-TENTH", "promotion", 4.25, null)]
    [InlineData("SIM-THREE", "promotion", 3, null)]
    [InlineData("SIM-FREE-DELIVERY", "loyalty", 5, "delivery")]
    public async Task A_code_takes_off_what_the_service_says(string code, string kind, double amount, string? charge)
    {
        PricingAnswer answer = (await QuoteAsync(Request(codes: code))).Value;

        answer.Discounts.ShouldBe(
            [
                new DiscountItem(
                    kind,
                    Money.Of((decimal)amount, "EUR"),
                    null,
                    charge is null ? null : ChargeKind.Of(charge))
            ]);
    }

    [Theory]
    [InlineData("SIM-EXPIRED", "order.code_refused", "expired", "expired")]
    [InlineData("SPRING", "order.code_unknown", "SPRING", null)]
    public async Task A_refused_code_is_the_customers_answer_and_is_asked_about_once(
        string code,
        string error,
        string said,
        string? reason)
    {
        Result<PricingAnswer> answer = await QuoteAsync(Request(codes: code));

        answer.Error.Code.ShouldBe(error);
        answer.Error.Type.ShouldBe(ErrorType.Rule);
        answer.Error.Description.ShouldContain(said);
        answer.Error.Texts.ShouldBe(
            reason is null
                ? [new ErrorText("refusedCode", code)]
                : [new ErrorText("refusedCode", code), new ErrorText("reason", reason)]);
        _server.LogEntries.Count.ShouldBe(1);
        _outcomes.ShouldBe([PricingMetrics.Refused]);
    }

    [Fact]
    public async Task An_outage_is_retried_and_then_retryable_by_the_customer()
    {
        Result<PricingAnswer> answer = await QuoteAsync(Request("SIM-DOWN"));

        answer.Error.ShouldBe(OrderErrors.PricingUnavailable);
        answer.Error.Type.ShouldBe(ErrorType.Unavailable);
        _server.LogEntries.Count.ShouldBe(ExternalPricingHop.MaxRetryAttempts + 1);
        _outcomes.ShouldBe([PricingMetrics.Unavailable]);
    }

    /// <summary>A visitor has no account to answer for what they ask, so their failures stay among visitors' quotes
    /// (ADR-429).</summary>
    [Fact]
    public async Task Quotes_that_fail_for_visitors_leave_a_customers_quote_and_reservation_priced()
    {
        for (int i = 0; i < ExternalPricingHop.CircuitBreakerMinimumThroughput; i++)
            (await QuoteAsync(Visitors("SIM-DOWN"))).Error.ShouldBe(OrderErrors.PricingUnavailable);

        int asked = _server.LogEntries.Count;
        (await QuoteAsync(Visitors())).Error.ShouldBe(OrderErrors.PricingUnavailable);
        _server.LogEntries.Count.ShouldBe(asked, "the visitors' circuit is open");

        (await QuoteAsync(Request())).IsSuccess.ShouldBeTrue();
        (await ReserveAsync(OrderId.New(), Request())).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Visitors_have_so_many_quotes_open_and_one_more_is_refused_unasked()
    {
        using CancellationTokenSource gone = new();
        Task[] open =
        [
            .. Enumerable
                .Range(0, ExternalPricingHop.VisitorMaxConcurrentCalls)
                .Select(_ => Step().QuoteAsync(Visitors("SIM-SLOW"), gone.Token))
        ];

        (await QuoteAsync(Visitors())).Error.ShouldBe(OrderErrors.PricingUnavailable);
        (await QuoteAsync(Request())).IsSuccess.ShouldBeTrue();

        await gone.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => Task.WhenAll(open));
    }

    [Fact]
    public async Task A_service_that_is_slow_is_given_up_on_before_it_answers()
    {
        // The one test about the deadlines, so the one host that keeps them.
        using ServiceProvider impatient = External().BuildServiceProvider();

        Result<PricingAnswer> answer = await impatient.GetRequiredService<IPricingStep>()
            .QuoteAsync(Request("SIM-SLOW"), TestContext.Current.CancellationToken);

        // Waited out, the simulator's answer is a price, so the refusal is the budget's and needs no clock.
        answer.Error.ShouldBe(OrderErrors.PricingUnavailable);
    }

    [Fact]
    public async Task A_caller_who_goes_away_is_a_cancellation_and_no_outage()
    {
        using CancellationTokenSource gone = new(TimeSpan.FromMilliseconds(200));

        await Should.ThrowAsync<OperationCanceledException>(() => Step().QuoteAsync(Request("SIM-SLOW"), gone.Token));

        _outcomes.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_service_is_told_what_the_document_names_and_nothing_else()
    {
        await QuoteAsync(Request());

        WireMock.IRequestMessage call = _server.LogEntries.ShouldHaveSingleItem().RequestMessage!;
        call.Path.ShouldBe("/v1/quotes");
        call.Headers!["Authorization"].Single().ShouldBe($"Bearer {Key}");
        JsonElement expected = JsonSerializer.SerializeToElement(
            new
            {
                customerId = Customer.Value,
                currency = "EUR",
                subtotalMinor = 4250,
                lines = (object[])
                [
                    new { productId = Cheese.Value, quantity = 1.25m, unit = "KGM", amountMinor = 1250 },
                    new { productId = Lamp.Value, quantity = 1m, unit = "C62", amountMinor = 3000 }
                ],
                destination = new
                {
                    postalCode = "050000",
                    city = "Almaty",
                    country = "KZ",
                    latitude = 43.25m,
                    longitude = (decimal?)76.9m
                },
                codes = Array.Empty<string>()
            });
        using JsonDocument sent = JsonDocument.Parse(call.Body!);
        JsonElement.DeepEquals(sent.RootElement, expected).ShouldBeTrue(call.Body);
    }

    [Fact]
    public async Task A_reservation_is_asked_under_the_orders_id_from_what_its_quote_was()
    {
        OrderId order = OrderId.New();

        PricingAnswer quoted = (await QuoteAsync(Request(codes: "SIM-THREE"))).Value;
        PricingAnswer reserved = (await ReserveAsync(order, Request(codes: "SIM-THREE"))).Value;

        reserved.Charges.ShouldBe(quoted.Charges);
        reserved.Discounts.ShouldBe(quoted.Discounts);
        WireMock.IRequestMessage[] calls = [.. _server.LogEntries.Select(e => e.RequestMessage!)];
        calls.Select(c => $"{c.Method} {c.Path}").Distinct()
            .ShouldBe(["POST /v1/quotes", $"PUT /v1/reservations/{order}"]);
        calls[^1].Body.ShouldBe(calls[0].Body);
        _ledger.Opened.ShouldBe([order], "a quote reserves nothing");
        _outcomes.ShouldBe([PricingMetrics.Quoted, PricingMetrics.Reserved]);
    }

    [Fact]
    public async Task A_code_used_once_is_quoted_until_an_order_reserves_it_and_is_refused_to_the_next()
    {
        (await QuoteAsync(Request(codes: "SIM-ONCE"))).IsSuccess.ShouldBeTrue();
        (await QuoteAsync(Request(codes: "SIM-ONCE"))).IsSuccess.ShouldBeTrue();

        (await ReserveAsync(OrderId.New(), Request(codes: "SIM-ONCE"))).IsSuccess.ShouldBeTrue();
        Result<PricingAnswer> second = await ReserveAsync(OrderId.New(), Request(codes: "SIM-ONCE"));

        second.Error.Code.ShouldBe("order.code_refused");
        second.Error.Description.ShouldContain("already-used");

        Result<PricingAnswer> third = await ReserveAsync(OrderId.New(), Request(codes: "SIM-ONCE"));
        third.IsFailure.ShouldBeTrue("a refusal does not give the code back");
        third.Error.Code.ShouldBe("order.code_refused");
    }

    [Fact]
    public async Task A_reservation_is_on_record_before_the_service_is_asked_whatever_it_then_answers()
    {
        OrderId order = OrderId.New();
        _ledger.Opening = () => _server.LogEntries.ShouldBeEmpty();

        (await ReserveAsync(order, Request("SIM-DOWN"))).Error.ShouldBe(OrderErrors.PricingUnavailable);

        _ledger.Opened.ShouldBe([order]);
    }

    [Fact]
    public async Task An_order_the_service_is_not_asked_about_reserves_nothing()
    {
        (await ReserveAsync(OrderId.New(), Request() with { Destination = null })).IsFailure.ShouldBeTrue();

        _ledger.Opened.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("release")]
    public async Task A_reservation_is_ended_by_a_call_with_the_key_and_no_body(string call)
    {
        Guid order = Guid.CreateVersion7();

        await SettleAsync(order, call);

        WireMock.IRequestMessage sent = _server.LogEntries.ShouldHaveSingleItem().RequestMessage!;
        $"{sent.Method} {sent.Path}".ShouldBe($"POST /v1/reservations/{order}/{call}");
        sent.Headers!["Authorization"].Single().ShouldBe($"Bearer {Key}");
        sent.Body.ShouldBeNullOrEmpty();
    }

    [Theory]
    [InlineData(200)]
    [InlineData(302)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(503)]
    public async Task Any_answer_but_the_documents_leaves_the_reservation_to_be_ended(int status)
    {
        _server
            .Given(WireMock.RequestBuilders.Request.Create().WithPath("/v1/reservations/*/commit").UsingPost())
            .AtPriority(int.MinValue)
            .RespondWith(Response.Create().WithStatusCode(status));

        await Should.ThrowAsync<HttpRequestException>(() => SettleAsync(Guid.CreateVersion7(), "commit"));
    }

    [Theory]
    [InlineData("/promotions")]
    [InlineData("/promotions/")]
    public async Task A_path_in_the_configured_address_is_kept(string path)
    {
        using ServiceProvider provider = Patient(External(path)).BuildServiceProvider();

        await provider.GetRequiredService<IPricingStep>()
            .QuoteAsync(Request(), TestContext.Current.CancellationToken);

        _server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Path.ShouldBe("/promotions/v1/quotes");
    }

    [Theory]
    [InlineData("JPY", 900, 900)]
    [InlineData("KWD", 1.234, 1234)]
    public async Task An_amount_travels_at_its_currencys_own_exponent(string currency, double subtotal, long minor)
    {
        Answer(200, $$"""{"charges":[{"kind":"delivery","amountMinor":{{minor}}}],"discounts":[]}""");
        Money goods = Money.Of((decimal)subtotal, currency);

        PricingAnswer answer = (await QuoteAsync(
            Request() with { Subtotal = goods, Lines = [new PricingLine(Lamp, 1m, "C62", goods)] })).Value;

        answer.Charges.ShouldHaveSingleItem().Amount.ShouldBe(goods);
        using JsonDocument sent = JsonDocument.Parse(_server.LogEntries.Single().RequestMessage!.Body!);
        sent.RootElement.GetProperty("subtotalMinor").GetInt64().ShouldBe(minor);
    }

    [Fact]
    public async Task A_cart_with_no_destination_yet_is_refused_without_asking()
    {
        Result<PricingAnswer> answer = await QuoteAsync(Request() with { Destination = null });

        answer.Error.ShouldBe(OrderErrors.DestinationNeeded);
        _server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Goods_no_order_could_hold_are_refused_without_asking()
    {
        Result<PricingAnswer> answer = await QuoteAsync(
            Request() with { Subtotal = Money.Of(OrderAmounts.Ceiling, "EUR") });

        answer.Error.ShouldBe(OrderErrors.TotalBeyondCeiling);
        _server.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(200, "not json")]
    [InlineData(200, "null")]
    [InlineData(200, "{}")]
    [InlineData(200, """{"charges":[]}""")]
    [InlineData(200, """{"charges":[null],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"Delivery","amountMinor":5}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery"}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery","amountMinor":"5"}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery","amountMinor":0}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery","amountMinor":-5}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery","amountMinor":4.5}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery","amountMinor":100000000000000000}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"tip","amountMinor":5}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[{"kind":"delivery","amountMinor":5,"taxCategory":"A B"}],"discounts":[]}""")]
    [InlineData(
        200,
        """{"charges":[{"kind":"fee","amountMinor":5},{"kind":"fee","amountMinor":5}],"discounts":[]}""")]
    [InlineData(200, """{"charges":[],"discounts":[null]}""")]
    [InlineData(200, """{"charges":[],"discounts":[{"kind":"a b","amountMinor":5}]}""")]
    [InlineData(200, """{"charges":[],"discounts":[{"kind":"promotion","amountMinor":4251}]}""")]
    [InlineData(200, """{"charges":[],"discounts":[{"kind":"promotion","amountMinor":5,"charge":"delivery"}]}""")]
    [InlineData(
        200,
        """
        {"charges":[],"discounts":[
        {"kind":"promotion","amountMinor":5,"productId":"01980000-0000-7000-8000-000000000000"}]}
        """)]
    [InlineData(422, """{"code":"OTHER","reason":"expired"}""")]
    [InlineData(422, """{"code":"SPRING","reason":"It has expired"}""")]
    [InlineData(422, """{"code":"SPRING"}""")]
    [InlineData(201, """{"charges":[],"discounts":[]}""")]
    [InlineData(302, "")]
    [InlineData(400, "{}")]
    [InlineData(401, "")]
    public async Task An_answer_the_document_does_not_give_prices_nothing(int status, string body)
    {
        Answer(status, body);

        (await QuoteAsync(Request(codes: "SPRING"))).Error.ShouldBe(OrderErrors.PricingUnavailable);

        _outcomes.ShouldBe([PricingMetrics.Unavailable]);
    }

    [Fact]
    public async Task What_the_service_sent_reaches_no_log()
    {
        Answer(200, "{}", "application/json; charset=sent-by-the-service");

        (await QuoteAsync(Request())).Error.ShouldBe(OrderErrors.PricingUnavailable);

        _warnings.ShouldHaveSingleItem().ShouldContain("no JSON this reads");
        _warnings[0].ShouldNotContain("sent-by-the-service");
    }

    [Theory]
    [InlineData(1250, 1, false)]
    [InlineData(1251, 1, true)]
    [InlineData(700, 2, true)]
    public async Task Discounts_off_a_line_are_together_at_most_the_line(int minor, int times, bool fault)
    {
        string discount =
            $$"""{"kind":"promotion","amountMinor":{{minor}},"productId":"{{Cheese.Value}}"}""";
        Answer(200, $$"""{"charges":[],"discounts":[{{string.Join(',', Enumerable.Repeat(discount, times))}}]}""");

        (await QuoteAsync(Request())).IsFailure.ShouldBe(fault);
    }

    [Theory]
    [InlineData(3000, false)]
    [InlineData(3001, true)]
    public async Task A_discount_off_the_order_is_at_most_what_the_lines_have_left(int minor, bool fault)
    {
        // Listed before the line's own, which Ordering takes first whatever the order (ADR-339).
        Answer(
            200,
            $$"""
            {"charges":[],"discounts":[
                {"kind":"voucher","amountMinor":{{minor}}},
                {"kind":"promotion","amountMinor":1250,"productId":"{{Cheese.Value}}"}]}
            """);

        Result<PricingAnswer> answer = await QuoteAsync(Request());

        answer.IsFailure.ShouldBe(fault);
        if (!fault)
            Should.NotThrow(() => Placed(answer.Value)).Total.Amount.ShouldBe(0m);
    }

    [Fact]
    public async Task An_answer_too_large_to_be_a_quote_is_refused_unread()
    {
        Answer(200, """{"charges":[],"discounts":[]}""" + new string(' ', ExternalPricingHop.MaxAnswerBytes));

        (await QuoteAsync(Request())).Error.ShouldBe(OrderErrors.PricingUnavailable);
    }

    [Theory]
    [InlineData("Production", "http://pricing.example/", Key, "plain HTTP")]
    [InlineData("Production", "https://pricing.example/", null, PricingRegistration.ApiKeyKey)]
    [InlineData("Development", "http://pricing.example/", " ", PricingRegistration.ApiKeyKey)]
    [InlineData("Production", null, Key, PricingRegistration.BaseUrlKey)]
    [InlineData("Production", "pricing.example", Key, PricingRegistration.BaseUrlKey)]
    [InlineData("Production", "ftp://pricing.example/", Key, PricingRegistration.BaseUrlKey)]
    [InlineData("Production", "https://someone:not-a-real-password@pricing.example/", Key, "user information")]
    [InlineData("Production", "https://pricing.example/?tenant=1", Key, "a query")]
    public void A_service_the_host_could_not_ask_safely_refuses_the_host(
        string environment,
        string? baseUrl,
        string? key,
        string named)
    {
        string message = Should.Throw<InvalidOperationException>(
            () => Registered(environment, ("Mode", "External"), ("BaseUrl", baseUrl), ("ApiKey", key))).Message;

        message.ShouldContain(named);
        message.ShouldNotContain("not-a-real");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("BuiltIn")]
    public void A_host_that_names_no_service_keeps_the_built_in_rule(string? mode) =>
        Registered(Environments.Production, ("Mode", mode))
            .Where(d => d.ServiceType == typeof(IPricingStep))
            .ShouldHaveSingleItem()
            .ImplementationType.ShouldBe(typeof(BuiltInPricing));

    [Fact]
    public void An_external_service_takes_the_built_in_rules_place_and_not_a_place_beside_it() =>
        Registered(
                Environments.Production,
                ("Mode", "External"),
                ("BaseUrl", "https://pricing.example"),
                ("ApiKey", Key))
            .Where(d => d.ServiceType == typeof(IPricingStep))
            .ShouldHaveSingleItem()
            .ImplementationType.ShouldBe(typeof(HttpPricingStep));

    private void Answer(int status, string body, string contentType = "application/json") => _server
        .Given(WireMock.RequestBuilders.Request.Create().WithPath("/v1/quotes").UsingPost())
        .AtPriority(int.MinValue)
        .RespondWith(
            Response.Create()
                .WithStatusCode(status)
                .WithHeader("Content-Type", contentType)
                .WithHeader("Location", "/elsewhere")
                .WithBody(body));

    private IPricingStep Step() => _provider.GetRequiredService<IPricingStep>();

    private Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request) =>
        Step().QuoteAsync(request, TestContext.Current.CancellationToken);

    private Task<Result<PricingAnswer>> ReserveAsync(OrderId order, PricingRequest request) =>
        Step().ReserveAsync(order, request, TestContext.Current.CancellationToken);

    private Task SettleAsync(Guid order, string call) =>
        _provider.GetRequiredService<IReservationSettler>().SettleAsync(
            order,
            Enum.Parse<ReservationCall>(call, ignoreCase: true),
            TestContext.Current.CancellationToken);

    private static PricingRequest Request(string postalCode = "050000", params string[] codes) =>
        new(
            Customer,
            [
                new PricingLine(Cheese, 1.25m, "KGM", Money.Of(12.5m, "EUR")),
                new PricingLine(Lamp, 1m, "C62", Money.Of(30m, "EUR"))
            ],
            Money.Of(42.5m, "EUR"),
            new PricingDestination(postalCode, "Almaty", "KZ", 43.25m, 76.9m),
            codes);

    private static PricingRequest Visitors(string postalCode = "050000") =>
        Request(postalCode) with { Customer = null };

    /// <summary>The order itself over an answer the adapter passed, which is what its checks are for.</summary>
    private static Order Placed(PricingAnswer answer) =>
        Order.Place(
            Customer,
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new OrderItem(Cheese, "KGM", 1.25m, Money.Of(10m, "EUR"), 0m),
                new OrderItem(Lamp, "C62", 1m, Money.Of(30m, "EUR"), 0m)
            ],
            "EUR",
            [],
            DateTimeOffset.UnixEpoch,
            charges: [.. answer.Charges.Select(c => new ChargeItem(c.Kind, c.Amount))],
            discounts: answer.Discounts);

    private ServiceCollection External(string path = "")
    {
        ServiceCollection services = Registered(
            Environments.Development,
            ("Mode", "External"),
            ("BaseUrl", _server.Urls[0] + path),
            ("ApiKey", Key));
        services.Replace(ServiceDescriptor.Singleton<IReservationLedger>(_ledger));

        return services;
    }

    /// <summary>The adapter with no deadline, since a starved server past one is asked again (§9.7).</summary>
    /// <remarks>The generators, as <c>Timeout</c> is range-checked (§9.7); the client's own is the third.</remarks>
    private static ServiceCollection Patient(ServiceCollection services)
    {
        string[] clients =
        [
            ExternalPricingHop.ClientName,
            ExternalPricingHop.VisitorClientName,
            ExternalPricingHop.SettlementClientName
        ];

        foreach (string client in clients)
        {
            services.PostConfigure<HttpStandardResilienceOptions>(
                $"{client}-standard",
                options =>
                {
                    options.AttemptTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
                    options.TotalRequestTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
                });
            services.AddHttpClient(client, http => http.Timeout = Timeout.InfiniteTimeSpan);
        }

        return services;
    }

    private static ServiceCollection Registered(string environment, params (string Key, string? Value)[] settings)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                settings.Select(s => KeyValuePair.Create($"{PricingOptions.SectionName}:{s.Key}", s.Value)))
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<PricingMetrics>();
        services.AddSingleton<IPricingStep, BuiltInPricing>();
        services.AddPricingStep(configuration, new HostNamed(environment));
        return services;
    }

    /// <summary>The table's place, which a suite over SQL Server tests.</summary>
    private sealed class Ledger : IReservationLedger
    {
        public List<OrderId> Opened { get; } = [];

        public Action Opening { get; set; } = () => { };

        public Task OpenAsync(OrderId order, CancellationToken ct)
        {
            Opening();
            Opened.Add(order);
            return Task.CompletedTask;
        }

        public Task<bool> KeepAsync(OrderId order, CancellationToken ct) => throw new NotSupportedException();

        public Task GiveBackAsync(OrderId order) => throw new NotSupportedException();
    }

    /// <summary>Each warning as a sink would write it, its exception included.</summary>
    private sealed class Warnings(List<string> written) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && eventId.Name == "Unanswered")
                written.Add($"{formatter(state, exception)} {exception}");
        }

        public void Dispose()
        {
        }
    }

    private sealed class HostNamed(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;

        public string ApplicationName { get; set; } = "Ordering.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
