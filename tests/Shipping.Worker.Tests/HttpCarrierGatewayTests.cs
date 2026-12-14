using Common.TestSupport;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Shipping.Application.Carrier;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Carrier;
using Shipping.TestSupport;
using Shouldly;
using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;
using CarrierRegistration = Shipping.Infrastructure.Carrier.DependencyInjection;

namespace Shipping.Worker.Tests;

/// <summary>The adapter over a real HTTP server loading the simulator's own mappings (§12.7).</summary>
public sealed class HttpCarrierGatewayTests : IClassFixture<HttpCarrierGatewayTests.CarrierHost>
{
    /// <summary>One server and one host for the class, as a host over an unreachable broker is slow to stop.</summary>
    public sealed class CarrierHost : IDisposable
    {
        public CarrierHost()
        {
            // Loopback, not WireMock's default of every interface, which a workstation firewall stops to ask about.
            Server = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
            Factory = new PatientFactory(Server.Urls[0] + "/");
        }

        public WireMockServer Server { get; }

        public ShippingWorkerFactory Factory { get; }

        public void Dispose()
        {
            Factory.Dispose();
            Server.Stop();
        }

        /// <summary>A host with no deadline on a hop, since a starved server past one is asked again (§9.7).</summary>
        private sealed class PatientFactory(string carrierBaseUrl)
            : ShippingWorkerFactory(Unreachable.Sql, Unreachable.Rabbit, carrierBaseUrl)
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                base.ConfigureWebHost(builder);

                // The generators, as Timeout is range-checked.
                builder.ConfigureTestServices(services =>
                    services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
                    {
                        options.AttemptTimeout.TimeoutGenerator =
                            _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
                        options.TotalRequestTimeout.TimeoutGenerator =
                            _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
                    }));
            }
        }
    }

    private readonly WireMockServer _server;
    private readonly ShippingWorkerFactory _factory;

    public HttpCarrierGatewayTests(CarrierHost host)
    {
        _server = host.Server;
        _factory = host.Factory;

        // Each test starts from the simulator's files alone: no stub another
        // test added, and no request it made.
        _server.ResetLogEntries();
        _server.ResetMappings();
        _server.ReadStaticMappings(SimulatorMappings.Directory());
    }

    private ICarrierGateway Carrier() =>
        _factory.Services.CreateScope().ServiceProvider.GetRequiredService<ICarrierGateway>();

    private static BookingRequest Booking(string postalCode, ShipmentId? shipment = null, OrderId? order = null) =>
        new(
            shipment ?? ShipmentId.New(),
            order ?? new OrderId(Guid.CreateVersion7()),
            new DeliveryAddress("1 Abay Avenue", null, "Almaty", postalCode, "KZ"));

    private int Calls(string path) =>
        _server.LogEntries.Count(e => e.RequestMessage!.Path == path);

    [Fact]
    public async Task An_ordinary_address_books_and_the_key_is_the_shipments()
    {
        ShipmentId shipment = ShipmentId.New();
        CancellationToken ct = TestContext.Current.CancellationToken;

        BookingResult result = await Carrier().BookAsync(Booking("050000", shipment), ct);

        BookingResult.Booked booked = result.ShouldBeOfType<BookingResult.Booked>();
        booked.Reference.ShouldBe("crr_SIM-OK");
        booked.TrackingNumber.ShouldBe("TRK-SIM-OK");
        _server.LogEntries.ShouldAllBe(e =>
            e.RequestMessage!.Headers!["Idempotency-Key"].Single() == $"book:{shipment.Value}");
    }

    [Fact]
    public async Task The_carrier_is_shown_the_address_and_the_shipments_and_orders_ids_and_nothing_else()
    {
        ShipmentId shipment = ShipmentId.New();
        OrderId order = new(Guid.CreateVersion7());

        await Carrier().BookAsync(Booking("050000", shipment, order), TestContext.Current.CancellationToken);

        ILogEntry call = _server.LogEntries.ShouldHaveSingleItem();
        using JsonDocument body = JsonDocument.Parse(call.RequestMessage!.Body!);
        JsonElement root = body.RootElement;

        // The whole shape, since a field added to the body is a fact the carrier is shown.
        root.EnumerateObject().Select(p => p.Name).ShouldBe(
            ["shipmentId", "orderId", "address"],
            ignoreOrder: true);
        root.GetProperty("address").EnumerateObject().Select(p => p.Name).ShouldBe(
            [
                "line1", "line2", "city", "postalCode", "country", "apartment", "entrance", "floor", "entryCode",
                "courierComment", "leaveAtDoor", "latitude", "longitude"
            ],
            ignoreOrder: true);
        root.GetProperty("shipmentId").GetGuid().ShouldBe(shipment.Value);
        root.GetProperty("orderId").GetGuid().ShouldBe(order.Value);
        root.GetProperty("address").GetProperty("line1").GetString().ShouldBe("1 Abay Avenue");
        call.RequestMessage.Headers!["Authorization"]
            .Single()
            .ShouldBe($"Bearer {ShippingWorkerFactory.LocalCarrierApiKey}");
    }

    [Fact]
    public async Task The_courier_is_handed_the_orders_delivery_details()
    {
        BookingRequest plain = Booking("050000");
        BookingRequest request = plain with
        {
            Address = plain.Address with
            {
                Details = new DeliveryDetails("12", "3", "ground", "4521#", "Ring twice", true, 43.238949m, -76.945465m)
            }
        };

        await Carrier().BookAsync(request, TestContext.Current.CancellationToken);

        using JsonDocument body = JsonDocument.Parse(_server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!);
        JsonElement address = body.RootElement.GetProperty("address");

        // ADR-290: what the order holds, the door's code included, since the courier is who stands at the door.
        address.GetProperty("apartment").GetString().ShouldBe("12");
        address.GetProperty("entrance").GetString().ShouldBe("3");
        address.GetProperty("floor").GetString().ShouldBe("ground");
        address.GetProperty("entryCode").GetString().ShouldBe("4521#");
        address.GetProperty("courierComment").GetString().ShouldBe("Ring twice");
        address.GetProperty("leaveAtDoor").GetBoolean().ShouldBeTrue();
        address.GetProperty("latitude").GetDecimal().ShouldBe(43.238949m);
        address.GetProperty("longitude").GetDecimal().ShouldBe(-76.945465m);
    }

    [Fact]
    public async Task An_address_without_details_sends_each_as_null_and_the_door_unset()
    {
        await Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken);

        using JsonDocument body = JsonDocument.Parse(_server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!);
        JsonElement address = body.RootElement.GetProperty("address");

        foreach (string part in (string[])
            ["apartment", "entrance", "floor", "entryCode", "courierComment", "latitude", "longitude"])
        {
            address.GetProperty(part).ValueKind.ShouldBe(JsonValueKind.Null, part);
        }

        address.GetProperty("leaveAtDoor").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_refused_address_is_an_answer_and_is_not_retried()
    {
        BookingResult result = await Carrier().BookAsync(Booking("SIM-REFUSED"), TestContext.Current.CancellationToken);

        result.ShouldBe(new BookingResult.Refused("address_not_serviceable"));
        Calls("/v1/shipments").ShouldBe(1, "a refusal is an answer, and the pipeline does not retry a 422");
    }

    [Fact]
    public async Task A_refused_connection_is_unavailable_rather_than_a_refusal()
    {
        using ShippingWorkerFactory dead = new(Unreachable.Sql, Unreachable.Rabbit, "http://carrier.invalid/");
        ICarrierGateway carrier = dead.Services.CreateScope().ServiceProvider.GetRequiredService<ICarrierGateway>();

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            carrier.BookAsync(Booking("050000"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Every_attempt_and_every_bounded_delay_fit_inside_the_total()
    {
        TimeSpan worst = CarrierHop.AttemptTimeout * (CarrierHop.MaxRetryAttempts + 1) +
            CarrierHop.MaxRetryDelay * CarrierHop.MaxRetryAttempts;

        worst.ShouldBeLessThan(
            CarrierHop.TotalRequestTimeout,
            "PricingHop's argument: a total that cancels the last retry makes the retry count a fiction");
    }

    [Fact]
    public void The_attempt_timeout_is_outside_the_band_a_waiting_caller_is_sized_to()
    {
        // §9.7's 1-2 s band is a waiting caller's; this hop's row backs off, so it is sized to a third party.
        CarrierHop.AttemptTimeout.ShouldBeGreaterThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void The_breaker_samples_over_at_least_two_attempt_timeouts()
    {
        CarrierHop.CircuitBreakerSamplingDuration.ShouldBeGreaterThanOrEqualTo(
            CarrierHop.AttemptTimeout * 2,
            "the library validates this pair at startup, and a host that will not start is not a budget");
    }

    [Fact]
    public async Task A_cancel_goes_to_the_references_path_under_the_cancel_key()
    {
        ShipmentId shipment = ShipmentId.New();

        CancellationResult result = await Carrier()
            .CancelAsync(new CancellationRequest(shipment, "crr_SIM-OK"), TestContext.Current.CancellationToken);

        result.ShouldBe(new CancellationResult.Cancelled());
        ILogEntry call = _server.LogEntries.ShouldHaveSingleItem();
        call.RequestMessage!.Path.ShouldBe("/v1/shipments/crr_SIM-OK/cancel");
        call.RequestMessage.Headers!["Idempotency-Key"].Single().ShouldBe($"cancel:{shipment.Value}");
    }

    [Fact]
    public async Task A_carrier_that_has_already_collected_the_parcel_answers_too_late()
    {
        CancellationResult result = await Carrier()
            .CancelAsync(
                new CancellationRequest(ShipmentId.New(), "crr_SIM-LATE"),
                TestContext.Current.CancellationToken);

        result.ShouldBe(new CancellationResult.TooLate());
        Calls("/v1/shipments/crr_SIM-LATE/cancel").ShouldBe(1, "section 9: too late is an answer, not a fault");
    }

    [Fact]
    public async Task A_feed_is_translated_and_the_carriers_link_is_nowhere_in_it()
    {
        IReadOnlyList<CarrierEvent> page = await Carrier()
            .GetEventsAsync("crr_SIM-OK", TestContext.Current.CancellationToken);

        page.Select(e => (e.CarrierEventId, e.Status)).ShouldBe(
        [
            ("evt-collected", TrackingStatus.Collected),
            ("evt-delivered", TrackingStatus.Delivered)
        ]);
        page.ShouldAllBe(e => e.OccurredAt.Year == 2026);
        string.Join(" ", page.Select(e => e.ToString())).ShouldNotContain("carrier.example");
    }

    [Fact]
    public async Task A_page_the_carrier_ordered_backwards_is_returned_as_sent()
    {
        IReadOnlyList<CarrierEvent> page = await Carrier()
            .GetEventsAsync("crr_SIM-REVERSED", TestContext.Current.CancellationToken);

        // The adapter sorts nothing, as the domain's promotion is monotonic by rank and a sort would hide that.
        page.Select(e => e.Status).ShouldBe([TrackingStatus.Delivered, TrackingStatus.Collected]);
    }

    [Fact]
    public async Task A_status_nobody_agreed_is_unrecognised_and_moves_nothing()
    {
        string body =
            "{\"events\":[{\"id\":\"e1\",\"status\":\"teleported\",\"occurredAt\":\"2026-01-02T09:00:00Z\"}]}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments/crr_x/events").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(body));

        IReadOnlyList<CarrierEvent> page = await Carrier()
            .GetEventsAsync("crr_x", TestContext.Current.CancellationToken);

        page.ShouldHaveSingleItem().Status.ShouldBe(
            TrackingStatus.Unrecognised,
            "a conformist that faults on a new status stops tracking every shipment until a deploy");
    }

    [Fact]
    public async Task A_hostile_page_is_the_carrier_being_wrong_and_nothing_of_it_is_returned()
    {
        // SIM-STRANGE's timestamp is decades ahead, so the page is refused whole rather than partly kept.
        CarrierUnavailableException thrown = await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().GetEventsAsync("crr_SIM-STRANGE", TestContext.Current.CancellationToken));

        thrown.Message.ShouldNotContain("not-the-carrier.example");
    }

    [Fact]
    public async Task An_event_at_the_clock_skew_is_kept_and_one_a_tick_past_it_refuses_the_page()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTimeOffset now = new(2026, 1, 2, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset ceiling = now + CarrierHop.MaxClockSkew;
        (string Reference, DateTimeOffset At)[] pages = [("crr_edge", ceiling), ("crr_past", ceiling.AddTicks(1))];
        foreach ((string reference, DateTimeOffset at) in pages)
        {
            string body = JsonSerializer.Serialize(
                new { events = new[] { new { id = "e1", status = "delivered", occurredAt = at } } });
            _server
                .Given(Request.Create().WithPath($"/v1/shipments/{reference}/events").UsingGet())
                .AtPriority(0)
                .RespondWith(Response.Create().WithStatusCode(200).WithBody(body));
        }

        // The host's clock is the real one, so the gateway is built over the host's client with a fixed clock.
        using HttpClient http = _factory.Services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(nameof(ICarrierGateway));
        CarrierMetrics metrics = _factory.Services.GetRequiredService<CarrierMetrics>();
        HttpCarrierGateway carrier = new(http, metrics, new FixedClock(now));

        (await carrier.GetEventsAsync("crr_edge", ct)).ShouldHaveSingleItem().OccurredAt.ShouldBe(ceiling);
        await Should.ThrowAsync<CarrierUnavailableException>(() => carrier.GetEventsAsync("crr_past", ct));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task A_strange_booking_names_its_order_in_the_reference_and_so_in_the_feeds_path()
    {
        // A client scoping its reads to one order's polls needs a path no other order shares.
        CancellationToken ct = TestContext.Current.CancellationToken;
        OrderId first = new(Guid.CreateVersion7());
        OrderId second = new(Guid.CreateVersion7());

        BookingResult.Booked a = (await Carrier().BookAsync(Booking("SIM-STRANGE", order: first), ct))
            .ShouldBeOfType<BookingResult.Booked>();
        BookingResult.Booked b = (await Carrier().BookAsync(Booking("SIM-STRANGE", order: second), ct))
            .ShouldBeOfType<BookingResult.Booked>();

        a.Reference.ShouldBe($"crr_SIM-STRANGE-{first.Value}");
        b.Reference.ShouldBe($"crr_SIM-STRANGE-{second.Value}");
        await Should.ThrowAsync<CarrierUnavailableException>(() => Carrier().GetEventsAsync(a.Reference, ct));
        Calls($"/v1/shipments/{a.Reference}/events").ShouldBe(1);
        Calls($"/v1/shipments/{b.Reference}/events").ShouldBe(0);
    }

    [Fact]
    public async Task A_carrier_that_has_not_heard_of_the_booking_answers_an_empty_page_and_is_counted()
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments/crr_new/events").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(404));
        using OutboundCount notYetKnown = OutboundCounter.NotYetKnown(_factory.Services);
        using OutboundCount unavailable = OutboundCounter.Unavailable(_factory.Services);

        (await Carrier().GetEventsAsync("crr_new", TestContext.Current.CancellationToken)).ShouldBeEmpty();
        Calls("/v1/shipments/crr_new/events").ShouldBe(1, "a 404 is an answer, and the pipeline does not retry it");
        notYetKnown.Value.ShouldBe(1, "a missing route answers 404 too, and only the count tells a fleet of them");
        unavailable.Value.ShouldBe(0, "an answer, not a fault, so the row does not back off");
    }

    [Theory]
    [InlineData(201, "{\"status\":\"refused\",\"reference\":\"crr_x\",\"trackingNumber\":\"t\"}")]
    [InlineData(201, "{\"status\":\"booked\",\"trackingNumber\":\"t\"}")]
    [InlineData(201, "{\"status\":\"booked\",\"reference\":\"crr_x\"}")]
    [InlineData(201, "{\"status\":\"booked\",\"reference\":\"   \",\"trackingNumber\":\"t\"}")]
    [InlineData(201, "not json")]
    [InlineData(422, "{\"status\":\"refused\"}")]
    [InlineData(422, "{\"status\":\"booked\",\"code\":\"address_not_serviceable\"}")]
    [InlineData(200, "{\"status\":\"booked\",\"reference\":\"crr_x\",\"trackingNumber\":\"t\"}")]
    public async Task A_booking_body_that_contradicts_its_status_is_unavailable_never_an_answer(int status, string body)
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body));

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(200, "{\"status\":\"cancelled\",\"code\":null}", false)]
    [InlineData(200, "{\"status\":\"pending\"}", true)]
    [InlineData(202, "{\"status\":\"cancelled\"}", true)]
    [InlineData(409, "{\"status\":\"cancelled\"}", true)]
    public async Task A_cancel_answered_with_anything_else_is_the_carrier_being_wrong(
        int status,
        string body,
        bool throws)
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments/*/cancel").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body));

        Func<Task<CancellationResult>> call = () => Carrier()
            .CancelAsync(new CancellationRequest(ShipmentId.New(), "crr_x"), TestContext.Current.CancellationToken);

        if (throws)
            await Should.ThrowAsync<CarrierUnavailableException>(call);
        else
            (await call()).ShouldBe(new CancellationResult.Cancelled());
    }

    [Theory]
    [InlineData(CarrierLimits.MaxReferenceLength, true)]
    [InlineData(CarrierLimits.MaxReferenceLength + 1, false)]
    public async Task A_reference_longer_than_the_column_is_refused_before_it_is_recorded(int length, bool accepted)
    {
        string reference = new('r', length);
        string body = $"{{\"status\":\"booked\",\"reference\":\"{reference}\",\"trackingNumber\":\"t\"}}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(201).WithBody(body));

        Func<Task<BookingResult>> call = () => Carrier()
            .BookAsync(Booking("050000"), TestContext.Current.CancellationToken);

        if (accepted)
            (await call()).ShouldBe(new BookingResult.Booked(reference, "t"));
        else
            await Should.ThrowAsync<CarrierUnavailableException>(call);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public async Task A_reference_that_is_a_dot_segment_is_refused_before_it_is_recorded(string reference)
    {
        // Kept, it would be spliced into the cancel and events paths, where a
        // dot segment is resolved away and the call reaches another endpoint.
        string body = $"{{\"status\":\"booked\",\"reference\":\"{reference}\",\"trackingNumber\":\"t\"}}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(201).WithBody(body));

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(CarrierLimits.MaxTrackingNumberLength, true)]
    [InlineData(CarrierLimits.MaxTrackingNumberLength + 1, false)]
    public async Task A_tracking_number_longer_than_the_column_is_refused_before_it_is_recorded(
        int length,
        bool accepted)
    {
        string tracking = new('t', length);
        string body = $"{{\"status\":\"booked\",\"reference\":\"crr_x\",\"trackingNumber\":\"{tracking}\"}}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(201).WithBody(body));

        Func<Task<BookingResult>> call = () => Carrier()
            .BookAsync(Booking("050000"), TestContext.Current.CancellationToken);

        if (accepted)
            (await call()).ShouldBe(new BookingResult.Booked("crr_x", tracking));
        else
            await Should.ThrowAsync<CarrierUnavailableException>(call);
    }

    [Theory]
    [InlineData(CarrierLimits.MaxReasonLength, true)]
    [InlineData(CarrierLimits.MaxReasonLength + 1, false)]
    public async Task A_refusal_code_longer_than_the_column_is_refused_before_it_is_recorded(int length, bool accepted)
    {
        string code = new('c', length);
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response.Create().WithStatusCode(422).WithBody($"{{\"status\":\"refused\",\"code\":\"{code}\"}}"));

        Func<Task<BookingResult>> call = () => Carrier()
            .BookAsync(Booking("050000"), TestContext.Current.CancellationToken);

        if (accepted)
            (await call()).ShouldBe(new BookingResult.Refused(code));
        else
            await Should.ThrowAsync<CarrierUnavailableException>(call);
    }

    [Fact]
    public async Task A_body_in_a_charset_nobody_can_decode_is_unavailable_and_counted()
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithHeader("Content-Type", "application/json; charset=bogus")
                    .WithBody("{\"status\":\"booked\",\"reference\":\"crr_x\",\"trackingNumber\":\"t\"}"));
        using OutboundCount counted = OutboundCounter.Unavailable(_factory.Services);

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "one attempt, answered with a body this adapter cannot read");
    }

    [Theory]
    [InlineData("https://evil.example/track")]
    [InlineData("TRK@evil.example")]
    [InlineData("TRK.1")]
    [InlineData("TRK  12")]
    [InlineData(" TRK1")]
    [InlineData("TRK:1")]
    public async Task A_tracking_number_outside_the_contracts_alphabet_is_no_booking(string tracking)
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBodyAsJson(new { status = "booked", reference = "crr_x", trackingNumber = tracking }));
        using OutboundCount counted = OutboundCounter.Unavailable(_factory.Services);

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken));

        counted.Value.ShouldBe(1, "the despatch email carries it word for word, so only the alphabet passes (ADR-084)");
    }

    [Theory]
    [InlineData("TRK 12 34")]
    [InlineData("1Z999-AA_10")]
    [InlineData("KZ-ӘҒҚ-0042")]
    public async Task A_tracking_number_in_the_contracts_alphabet_is_booked(string tracking)
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBodyAsJson(new { status = "booked", reference = "crr_x", trackingNumber = tracking }));

        (await Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken))
            .ShouldBe(new BookingResult.Booked("crr_x", tracking));
    }

    [Theory]
    [InlineData("crr_\r\nforged")]
    [InlineData("crr_\u202Ex")]
    public async Task A_reference_holding_a_control_or_bidi_character_is_no_booking(string reference)
    {
        _server
            .Given(Request.Create().WithPath("/v1/shipments").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(201)
                    .WithBodyAsJson(new { status = "booked", reference, trackingNumber = "TRK1" }));

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().BookAsync(Booking("050000"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_event_id_longer_than_its_key_is_refused_with_the_page()
    {
        string id = new('e', CarrierLimits.MaxCarrierEventIdLength + 1);
        string page =
            $"{{\"events\":[{{\"id\":\"{id}\",\"status\":\"collected\",\"occurredAt\":\"2026-01-02T09:00:00Z\"}}]}}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments/crr_x/events").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(page));

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().GetEventsAsync("crr_x", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("2026-01-02T09:00:00")]
    [InlineData("2026-01-02")]
    public async Task An_event_time_with_no_offset_is_refused_with_the_page(string occurredAt)
    {
        string page = $"{{\"events\":[{{\"id\":\"e1\",\"status\":\"collected\",\"occurredAt\":\"{occurredAt}\"}}]}}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments/crr_x/events").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(page));

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().GetEventsAsync("crr_x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_event_time_keeps_the_offset_the_carrier_gave_it()
    {
        string page =
            "{\"events\":[{\"id\":\"e1\",\"status\":\"collected\",\"occurredAt\":\"2026-01-02T09:00:00+05:00\"}]}";
        _server
            .Given(Request.Create().WithPath("/v1/shipments/crr_x/events").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(page));

        IReadOnlyList<CarrierEvent> read = await Carrier()
            .GetEventsAsync("crr_x", TestContext.Current.CancellationToken);

        read.ShouldHaveSingleItem().OccurredAt.Offset.ShouldBe(TimeSpan.FromHours(5));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_refused_key_is_unavailable_on_every_route_never_an_answer(int status)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        _server
            .Given(Request.Create().WithPath("/v1/shipments*").UsingAnyMethod())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status));

        await Should.ThrowAsync<CarrierUnavailableException>(() => Carrier().BookAsync(Booking("050000"), ct));
        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().CancelAsync(new CancellationRequest(ShipmentId.New(), "crr_x"), ct));
        await Should.ThrowAsync<CarrierUnavailableException>(() => Carrier().GetEventsAsync("crr_x", ct));

        // The stub was asked once by each call, so no route's throw came from somewhere short of the carrier.
        _server.LogEntries.Select(e => e.RequestMessage!.Path).ShouldBe(
            ["/v1/shipments", "/v1/shipments/crr_x/cancel", "/v1/shipments/crr_x/events"]);
    }

    [Fact]
    public async Task A_page_longer_than_the_bound_is_refused()
    {
        string events = string.Join(
            ",",
            Enumerable.Range(0, CarrierHop.MaxEventsPerPage + 1).Select(i =>
                $"{{\"id\":\"e{i}\",\"status\":\"in_transit\",\"occurredAt\":\"2026-01-02T09:00:00Z\"}}"));
        _server
            .Given(Request.Create().WithPath("/v1/shipments/crr_x/events").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(200).WithBody($"{{\"events\":[{events}]}}"));

        await Should.ThrowAsync<CarrierUnavailableException>(() =>
            Carrier().GetEventsAsync("crr_x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_callers_own_cancellation_is_not_counted_against_the_carrier()
    {
        using OutboundCount counted = OutboundCounter.Unavailable(_factory.Services);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() =>
            Carrier().BookAsync(Booking("050000"), cancelled.Token));

        counted.Value.ShouldBe(0, "a pass cancelled at shutdown is not a carrier incident");
    }

    [Theory]
    [InlineData("http://carrier.example/", false)]
    [InlineData("https://carrier.example/", true)]
    public void Outside_development_only_an_https_carrier_is_accepted(string address, bool starts)
    {
        using ShippingWorkerFactory factory = new(Unreachable.Sql, Unreachable.Rabbit, address);
        using WebApplicationFactory<Program> production =
            factory.WithWebHostBuilder(b => b.UseEnvironment("Production").AcceptPlaintext(
                "Shipping", "RabbitMq"));

        if (starts)
            production.Services.GetRequiredService<ICarrierGateway>().ShouldNotBeNull();
        else
        {
            Should
                .Throw<InvalidOperationException>(() => production.Services)
                .Message.ShouldContain("plain HTTP outside Development");
        }
    }

    [Theory]
    [InlineData("https://carrier.example/?tenant=kz")]
    [InlineData("https://carrier.example/#bookings")]
    public void A_base_url_with_a_query_or_fragment_stops_the_host(string address)
    {
        using ShippingWorkerFactory factory = new(Unreachable.Sql, Unreachable.Rabbit, address);

        Should
            .Throw<InvalidOperationException>(() => factory.Services)
            .Message.ShouldBe(
                $"{CarrierRegistration.BaseUrlKey} carries a query or fragment, " +
                "which no request to the carrier would keep.");
    }

    [Fact]
    public void A_missing_base_url_stops_the_host()
    {
        using ShippingWorkerFactory factory = new(Unreachable.Sql, Unreachable.Rabbit, carrierBaseUrl: "");

        Should
            .Throw<InvalidOperationException>(() => factory.Services)
            .Message.ShouldContain(CarrierRegistration.BaseUrlKey);
    }

    [Fact]
    public void A_missing_carrier_key_stops_the_host()
    {
        using ShippingWorkerFactory factory = new(
            Unreachable.Sql,
            Unreachable.Rabbit,
            "https://carrier.example/",
            carrierApiKey: " ");

        Should
            .Throw<InvalidOperationException>(() => factory.Services)
            .Message.ShouldContain(
                CarrierRegistration.ApiKeyKey,
                Case.Sensitive,
                "§15.4 marks the key required; a host must not call a carrier unauthenticated");
    }
}
