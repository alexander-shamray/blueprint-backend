using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure.Provider;
using Payments.TestSupport;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>The adapter's version 2 operations over the simulator's own mappings, and what it refuses.</summary>
/// <remarks><c>docs/protocols/payment-provider-v2.yaml</c> owns the format (ADR-234).</remarks>
public sealed class NeutralProtocolTests : IDisposable
{
    private const string Secret = "not-a-real-secret";

    // docs/protocols/payment-provider.md's worked example, byte for byte.
    private const string ExampleStamp = "1796378400";
    private const string ExampleSignature = "f3c595387489967d5d5891fc35f5c1e115babb130dc4dc95250d0bdd7f25f3c6";
    private const string ExampleBody =
        "{\"eventId\":\"evt_1\",\"reference\":\"psp_1\",\"kind\":\"authorised\",\"amountMinor\":4210," +
        "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}";

    private static readonly DateTimeOffset ExampleNow = DateTimeOffset.FromUnixTimeSeconds(1796378400);
    private static readonly Guid Order = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
    private static readonly Guid RefundId = Guid.Parse("0f4b7e1c-2a3d-4e5f-8a9b-0c1d2e3f4a5b");

    private readonly WireMockServer _server =
        WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

    private readonly ServiceProvider _services;

    public NeutralProtocolTests()
    {
        _server.ReadStaticMappings(SimulatorMappings.Directory());
        _services = Build(_server.Urls[0], Secret);
    }

    public void Dispose()
    {
        _services.Dispose();
        _server.Dispose();
    }

    private IPaymentProvider Provider => _services.GetRequiredService<IPaymentChannels>().For("default");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_simulator_offers_every_capability()
    {
        (await Provider.CapabilitiesAsync(Ct)).ShouldBe(new ProviderCapabilities(true, true, true, true, true));
    }

    [Fact]
    public async Task Capabilities_that_leave_the_read_by_start_key_unstated_do_not_offer_it()
    {
        Answers(
            "/v2/capabilities",
            200,
            "{\"holdBeforeCapture\":true,\"partialCapture\":true,\"partialRefund\":true,\"void\":true}",
            get: true);

        (await Provider.CapabilitiesAsync(Ct)).ShouldBe(new ProviderCapabilities(true, true, true, true, false));
    }

    [Fact]
    public async Task A_find_of_a_key_nothing_was_started_under_is_null_and_not_a_fault()
    {
        (await Provider.FindAsync($"start:{Order}", Ct)).ShouldBeNull();

        _server.LogEntries.ShouldHaveSingleItem().RequestMessage!.AbsolutePath.ShouldBe($"/v2/starts/start:{Order}");
    }

    [Theory]
    [InlineData("0a17", ProviderPayment.Authorised, 0)]
    [InlineData("0c17", ProviderPayment.Captured, 42.10)]
    public async Task A_find_answers_the_payment_started_under_the_key(string ending, string status, decimal captured)
    {
        string key = $"start:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c{ending}";

        ProviderPayment payment = (await Provider.FindAsync(key, Ct)).ShouldNotBeNull();

        payment.Reference.ShouldBe($"psp_{key}");
        payment.Status.ShouldBe(status);
        payment.AuthorisedAmount.ShouldBe(42.10m);
        payment.CapturedAmount.ShouldBe(captured);
        _server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Headers!.Keys.ShouldNotContain("Idempotency-Key");
    }

    [Theory]
    [InlineData(500, "{}")]
    [InlineData(200, "{\"status\":\"authorised\",\"authorisedMinor\":1,\"capturedMinor\":0,\"currency\":\"EUR\"}")]
    [InlineData(
        200,
        "{\"reference\":\"psp_x\",\"status\":\"lost\",\"authorisedMinor\":1,\"capturedMinor\":0," +
            "\"currency\":\"EUR\"}")]
    [InlineData(
        200,
        "{\"reference\":\"..\",\"status\":\"captured\",\"authorisedMinor\":1,\"capturedMinor\":1," +
            "\"currency\":\"EUR\"}")]
    public async Task A_find_answered_outside_the_protocol_is_a_fault(int status, string body)
    {
        Answers("/v2/starts/start:x", status, body, get: true);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Provider.FindAsync("start:x", Ct));
    }

    [Theory]
    [InlineData(42.03, ProviderAction.Redirect, "https://")]
    [InlineData(42.04, ProviderAction.Display, "SIMULATED-CODE-")]
    public async Task A_start_that_needs_the_customer_carries_its_action_and_expiry(
        decimal amount,
        string kind,
        string payloadStart)
    {
        StartResult.ActionRequired waiting = (await Provider.StartAsync(Start(amount), Ct))
            .ShouldBeOfType<StartResult.ActionRequired>();

        waiting.Reference.ShouldEndWith($"start:{Order}");
        waiting.Action.Kind.ShouldBe(kind);
        waiting.Action.Payload.ShouldStartWith(payloadStart);
        waiting.ExpiresAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData("http://pay.example/p")]
    [InlineData("https://pay.example@elsewhere.example/p")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/p")]
    public async Task A_redirect_that_is_no_https_address_is_a_fault(string payload)
    {
        Answers(
            "/v2/payments",
            201,
            $"{{\"status\":\"action_required\",\"reference\":\"psp_x\"," +
                $"\"action\":{{\"kind\":\"redirect\",\"payload\":\"{payload}\"}}," +
                "\"expiresAt\":\"2099-01-01T00:00:00Z\"}");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Provider.StartAsync(Start(42.03m), Ct));
    }

    [Fact]
    public async Task A_one_step_start_is_captured()
    {
        (await Provider.StartAsync(Start(42.06m), Ct)).ShouldBe(new StartResult.Captured($"psp_06_start:{Order}"));
    }

    [Fact]
    public async Task A_start_tells_the_provider_what_the_channel_configures_with_the_order_written_in()
    {
        await Provider.StartAsync(Start(42.10m), Ct);

        using JsonDocument sent = JsonDocument.Parse(_server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!);
        sent.RootElement.GetProperty("returnUrl").GetString().ShouldBe($"https://shop.example/orders/{Order}");
        sent.RootElement.GetProperty("description").GetString().ShouldBe($"Order {Order}");
        sent.RootElement.GetProperty("locale").GetString().ShouldBe("en");
    }

    [Fact]
    public async Task A_capture_is_keyed_by_the_order_and_carries_the_minor_amount()
    {
        CaptureResult result = await Provider.CaptureAsync(
            new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_1", 40.00m, "EUR"),
            Ct);

        result.ShouldBe(new CaptureResult.Captured());
        WireMock.Logging.ILogEntry sent = _server.LogEntries.ShouldHaveSingleItem();
        sent.RequestMessage!.Path.ShouldBe("/v2/payments/psp_1/capture");
        sent.RequestMessage.Headers!["Idempotency-Key"].ShouldHaveSingleItem().ShouldBe($"capture:{Order}");
        sent.RequestMessage.Body.ShouldBe("{\"amountMinor\":4000,\"currency\":\"EUR\"}");
    }

    [Fact]
    public async Task A_declined_capture_carries_the_providers_code()
    {
        (await Provider.CaptureAsync(
            new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_07_x", 42.07m, "EUR"),
            Ct))
            .ShouldBe(new CaptureResult.Declined("capture_expired"));
    }

    [Theory]
    [InlineData("psp_1", typeof(RefundResult.Succeeded))]
    [InlineData("psp_08_x", typeof(RefundResult.Accepted))]
    public async Task A_refund_is_keyed_by_its_own_id_and_is_settled_or_only_accepted(string reference, Type result)
    {
        RefundResult answer = await Provider.RefundAsync(
            new RefundRequest(RefundId, reference, 10.00m, "EUR", "customer_request"),
            Ct);

        answer.ShouldBeOfType(result);
        WireMock.Logging.ILogEntry sent = _server.LogEntries.ShouldHaveSingleItem();
        sent.RequestMessage!.Headers!["Idempotency-Key"].ShouldHaveSingleItem().ShouldBe($"refund:{RefundId}");
        using JsonDocument body = JsonDocument.Parse(sent.RequestMessage.Body!);
        body.RootElement.GetProperty("refundId").GetGuid().ShouldBe(RefundId);
        body.RootElement.GetProperty("amountMinor").GetInt64().ShouldBe(1000);
        body.RootElement.GetProperty("reason").GetString().ShouldBe("customer_request");
    }

    [Theory]
    [InlineData("psp_1", ProviderPayment.Authorised, 0)]
    [InlineData("psp_03_x", ProviderPayment.Pending, 0)]
    [InlineData("psp_04_x", ProviderPayment.Pending, 0)]
    [InlineData("psp_06_x", ProviderPayment.Captured, 42.10)]
    public async Task A_read_answers_the_payment_asked_for_at_its_currencys_exponent(
        string reference,
        string status,
        decimal captured)
    {
        ProviderPayment payment = (await Provider.GetAsync(reference, Ct)).ShouldNotBeNull();

        payment.Reference.ShouldBe(reference);
        payment.Status.ShouldBe(status);
        payment.AuthorisedAmount.ShouldBe(42.10m);
        payment.CapturedAmount.ShouldBe(captured);
        payment.Currency.ShouldBe("EUR");
        payment.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_read_of_a_payment_the_provider_does_not_hold_is_null_and_not_a_fault()
    {
        (await Provider.GetAsync("psp_unknown", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task A_read_lists_refunds_under_the_callers_ids()
    {
        Answers(
            "/v2/payments/psp_r",
            200,
            "{\"reference\":\"psp_r\",\"status\":\"captured\",\"authorisedMinor\":1500,\"capturedMinor\":1500," +
            $"\"currency\":\"JPY\",\"refunds\":[{{\"refundId\":\"{RefundId}\",\"status\":\"accepted\"," +
            "\"amountMinor\":500}]}",
            get: true);

        ProviderPayment payment = (await Provider.GetAsync("psp_r", Ct)).ShouldNotBeNull();

        payment.CapturedAmount.ShouldBe(1500m, "ADR-067: a yen is its own minor unit");
        payment.Refunds.ShouldHaveSingleItem().ShouldBe(new ProviderRefund(RefundId, ProviderRefund.Accepted, 500m));
    }

    [Theory]
    [InlineData("{\"status\":\"settled\",\"reference\":\"psp_x\"}")]
    [InlineData("{\"status\":\"authorised\"}")]
    [InlineData("{\"status\":\"authorised\",\"reference\":\"..\"}")]
    [InlineData("{\"status\":\"authorised\",\"reference\":\"psp\\u0007x\"}")]
    [InlineData("{\"status\":\"action_required\",\"reference\":\"psp_x\",\"expiresAt\":\"2100-01-01T00:00:00Z\"}")]
    [InlineData("{\"status\":\"action_required\",\"reference\":\"psp_x\"," +
        "\"action\":{\"kind\":\"redirect\",\"payload\":\"https://psp.example/\"}}")]
    [InlineData("{\"status\":\"action_required\",\"reference\":\"psp_x\"," +
        "\"action\":{\"kind\":\"telepathy\",\"payload\":\"x\"},\"expiresAt\":\"2100-01-01T00:00:00Z\"}")]
    [InlineData("{\"status\":\"action_required\",\"reference\":\"psp_x\"," +
        "\"action\":{\"kind\":\"display\",\"payload\":\" \"},\"expiresAt\":\"2100-01-01T00:00:00Z\"}")]
    public async Task A_start_answered_outside_the_protocol_is_a_fault_and_never_a_verdict(string body)
    {
        Answers("/v2/payments", 201, body);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Provider.StartAsync(Start(42.10m), Ct));
    }

    [Fact]
    public async Task An_action_too_long_for_a_client_to_use_is_a_fault()
    {
        string payload = new('x', ProviderLimits.MaxActionPayloadLength + 1);
        Answers(
            "/v2/payments",
            201,
            "{\"status\":\"action_required\",\"reference\":\"psp_x\",\"action\":{\"kind\":\"display\"," +
            $"\"payload\":\"{payload}\"}},\"expiresAt\":\"2100-01-01T00:00:00Z\"}}");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Provider.StartAsync(Start(42.10m), Ct));
    }

    [Theory]
    [InlineData(200, "{\"status\":\"authorised\"}")]
    [InlineData(402, "{\"status\":\"declined\"}")]
    [InlineData(402, "{\"status\":\"captured\",\"code\":\"x\"}")]
    [InlineData(201, "{\"status\":\"captured\"}")]
    public async Task A_capture_answered_outside_the_protocol_is_a_fault(int status, string body)
    {
        Answers("/v2/payments/psp_x/capture", status, body);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider.CaptureAsync(
                new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_x", 1m, "EUR"),
                Ct));
    }

    [Theory]
    [InlineData(201, "{\"status\":\"accepted\"}")]
    [InlineData(202, "{\"status\":\"succeeded\"}")]
    [InlineData(200, "{\"status\":\"succeeded\"}")]
    [InlineData(402, "{\"status\":\"declined\"}")]
    public async Task A_refund_whose_status_and_body_disagree_is_a_fault(int status, string body)
    {
        // "accepted" read as "succeeded" would publish a refund before the money moved.
        Answers("/v2/payments/psp_x/refunds", status, body);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
            Provider.RefundAsync(new RefundRequest(RefundId, "psp_x", 1m, "EUR", "r"), Ct));
    }

    [Theory]
    [InlineData("{\"reference\":\"psp_other\",\"status\":\"captured\",\"authorisedMinor\":1,\"capturedMinor\":1," +
        "\"currency\":\"EUR\"}")]
    [InlineData("{\"reference\":\"psp_x\",\"status\":\"settled\",\"authorisedMinor\":1,\"capturedMinor\":1," +
        "\"currency\":\"EUR\"}")]
    [InlineData("{\"reference\":\"psp_x\",\"status\":\"captured\",\"authorisedMinor\":-1,\"capturedMinor\":1," +
        "\"currency\":\"EUR\"}")]
    [InlineData("{\"reference\":\"psp_x\",\"status\":\"captured\",\"authorisedMinor\":1,\"capturedMinor\":1," +
        "\"currency\":\"euro\"}")]
    [InlineData("{\"reference\":\"psp_x\",\"status\":\"captured\",\"authorisedMinor\":1,\"capturedMinor\":1," +
        "\"currency\":\"EUR\",\"refunds\":[{\"status\":\"succeeded\",\"amountMinor\":1}]}")]
    [InlineData("{\"reference\":\"psp_x\",\"status\":\"captured\",\"authorisedMinor\":1,\"capturedMinor\":1," +
        "\"currency\":\"EUR\",\"refunds\":[{\"refundId\":\"0f4b7e1c-2a3d-4e5f-8a9b-0c1d2e3f4a5b\"," +
        "\"status\":\"lost\",\"amountMinor\":1}]}")]
    public async Task A_read_answered_outside_the_protocol_is_a_fault(string body)
    {
        Answers("/v2/payments/psp_x", 200, body, get: true);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Provider.GetAsync("psp_x", Ct));
    }

    [Fact]
    public async Task Capabilities_that_leave_one_unstated_are_a_fault()
    {
        Answers(
            "/v2/capabilities",
            200,
            "{\"holdBeforeCapture\":true,\"partialCapture\":true,\"void\":true}",
            get: true);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Provider.CapabilitiesAsync(Ct));
    }

    [Fact]
    public async Task An_amount_that_is_no_whole_number_of_minor_units_is_refused_before_any_call()
    {
        await Should.ThrowAsync<PaymentMismatchException>(() =>
            Provider.CaptureAsync(
                new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_1", 1.005m, "EUR"),
                Ct));
        await Should.ThrowAsync<PaymentMismatchException>(() =>
            Provider.RefundAsync(new RefundRequest(RefundId, "psp_1", 1.5m, "JPY", "r"), Ct));

        _server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_negative_amount_is_refused_before_any_call()
    {
        await Should.ThrowAsync<PaymentMismatchException>(() =>
            Provider.CaptureAsync(
                new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, "psp_1", -1.00m, "EUR"),
                Ct));
        await Should.ThrowAsync<PaymentMismatchException>(() =>
            Provider.RefundAsync(new RefundRequest(RefundId, "psp_1", -1m, "JPY", "r"), Ct));

        _server.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("")]
    public async Task A_reference_that_is_no_path_segment_is_refused_before_any_call(string reference)
    {
        await Should.ThrowAsync<PaymentMismatchException>(() => Provider.GetAsync(reference, Ct));
        await Should.ThrowAsync<PaymentMismatchException>(() =>
            Provider.CaptureAsync(
                new CaptureRequest(PaymentIntentId.First(new OrderId(Order)).Key, reference, 1m, "EUR"),
                Ct));

        _server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public void The_documented_example_is_accepted_and_read()
    {
        ProviderNotification read = Provider.ReadNotification(Signed(ExampleBody), ExampleNow);

        read.ShouldBe(
            new ProviderNotification(
                "evt_1",
                "psp_1",
                ProviderNotification.Authorised,
                42.10m,
                "EUR",
                DateTimeOffset.Parse("2026-12-04T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
                null));
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public void A_timestamp_at_the_edge_of_the_window_is_accepted(int seconds)
    {
        Provider.ReadNotification(Signed(ExampleBody), ExampleNow.AddSeconds(seconds)).EventId.ShouldBe("evt_1");
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void A_timestamp_outside_the_window_is_rejected_either_way(int seconds)
    {
        Rejection(Signed(ExampleBody), ExampleNow.AddSeconds(seconds))
            .ShouldBe(NotificationRejectedException.Timestamp);
    }

    [Fact]
    public void A_signature_under_another_secret_is_rejected()
    {
        string other = Convert.ToHexStringLower(
            NotificationSignature.Compute("another-secret", ExampleStamp, Encoding.UTF8.GetBytes(ExampleBody)));

        Rejection(Request(ExampleBody, ExampleStamp, other), ExampleNow)
            .ShouldBe(NotificationRejectedException.Signature);
    }

    [Fact]
    public void A_body_that_differs_from_the_signed_bytes_by_encoding_alone_is_rejected()
    {
        byte[] withMark = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(ExampleBody)];

        Rejection(Request(withMark, [ExampleStamp], [ExampleSignature]), ExampleNow)
            .ShouldBe(NotificationRejectedException.Signature);
    }

    [Fact]
    public void A_wrong_signature_is_rejected_as_such_even_when_the_timestamp_is_stale()
    {
        // The signature is judged first, so an unsigned caller learns nothing about the window.
        Rejection(Request(ExampleBody, ExampleStamp, new string('0', 64)), ExampleNow.AddHours(1))
            .ShouldBe(NotificationRejectedException.Signature);
    }

    [Fact]
    public void A_header_repeated_under_another_case_is_malformed()
    {
        // Two keys in a case-sensitive dictionary are still one header sent twice.
        Dictionary<string, IReadOnlyList<string>> headers = new(StringComparer.Ordinal)
        {
            ["X-Signature-Timestamp"] = [ExampleStamp],
            ["X-Signature"] = [ExampleSignature],
            ["x-signature"] = [new string('0', 64)]
        };

        Rejection(new ProviderNotificationRequest(Encoding.UTF8.GetBytes(ExampleBody), headers), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
    }

    [Fact]
    public void A_signature_in_upper_case_is_malformed()
    {
        // The protocol's document says lower case; a second spelling of one signature is not accepted.
        Rejection(Request(ExampleBody, ExampleStamp, ExampleSignature.ToUpperInvariant()), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
    }

    [Fact]
    public void A_refund_notification_carries_its_refund_id()
    {
        string body =
            "{\"eventId\":\"evt_2\",\"reference\":\"psp_1\",\"kind\":\"refund_succeeded\",\"amountMinor\":1000," +
            "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"," +
            $"\"refundId\":\"{RefundId}\"}}";

        Provider.ReadNotification(Signed(body), ExampleNow).RefundId.ShouldBe(RefundId);
    }

    [Fact]
    public void A_missing_repeated_or_unreadable_header_is_malformed()
    {
        byte[] body = Encoding.UTF8.GetBytes(ExampleBody);

        Rejection(Request(body, [], [ExampleSignature]), ExampleNow).ShouldBe(NotificationRejectedException.Malformed);
        Rejection(Request(body, [ExampleStamp], []), ExampleNow).ShouldBe(NotificationRejectedException.Malformed);
        Rejection(Request(body, [ExampleStamp, ExampleStamp], [ExampleSignature]), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
        Rejection(Request(body, [ExampleStamp], [ExampleSignature, ExampleSignature]), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
        Rejection(Request(body, ["soon"], [ExampleSignature]), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
        Rejection(Request(body, [ExampleStamp], ["not hexadecimal"]), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"eventId\":\"evt_1\"}")]
    [InlineData("{\"eventId\":\"evt_1 \",\"reference\":\"psp_1\",\"kind\":\"captured\",\"amountMinor\":1," +
        "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}")]
    [InlineData("{\"eventId\":\"evt_1\",\"reference\":\"psp_1\",\"kind\":\"rumoured\",\"amountMinor\":1," +
        "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}")]
    [InlineData("{\"eventId\":\"evt_1\",\"reference\":\"..\",\"kind\":\"captured\",\"amountMinor\":1," +
        "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}")]
    [InlineData("{\"eventId\":\"evt_1\",\"reference\":\"psp_1\",\"kind\":\"captured\",\"amountMinor\":-1," +
        "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}")]
    [InlineData("{\"eventId\":\"evt_1\",\"reference\":\"psp_1\",\"kind\":\"refund_succeeded\",\"amountMinor\":1," +
        "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}")]
    public void A_correctly_signed_body_outside_the_protocol_is_malformed(string body)
    {
        Rejection(Signed(body), ExampleNow).ShouldBe(NotificationRejectedException.Malformed);
    }

    [Fact]
    public void A_channel_with_no_secret_accepts_nothing()
    {
        using ServiceProvider unsigned = Build(_server.Urls[0], secret: null);
        IPaymentProvider provider = unsigned.GetRequiredService<IPaymentChannels>().For("default");

        Should
            .Throw<NotificationRejectedException>(() => provider.ReadNotification(Signed(ExampleBody), ExampleNow))
            .Reason.ShouldBe(NotificationRejectedException.Signature);
    }

    [Fact]
    public void A_notification_signed_with_the_previous_secret_is_read()
    {
        // A rotation: the sender still signs with the old secret while the new one is already configured.
        using ServiceProvider rotating = Build(_server.Urls[0], "the-new-secret", previous: Secret);
        IPaymentProvider provider = rotating.GetRequiredService<IPaymentChannels>().For("default");

        provider.ReadNotification(Signed(ExampleBody), ExampleNow).EventId.ShouldBe("evt_1");
        provider
            .ReadNotification(Request(ExampleBody, ExampleStamp, Sign("the-new-secret", ExampleBody)), ExampleNow)
            .EventId.ShouldBe("evt_1");
    }

    [Fact]
    public void A_notification_signed_with_neither_secret_is_refused()
    {
        using ServiceProvider rotating = Build(_server.Urls[0], "the-new-secret", previous: "the-old-secret");
        IPaymentProvider provider = rotating.GetRequiredService<IPaymentChannels>().For("default");

        Should
            .Throw<NotificationRejectedException>(() => provider.ReadNotification(Signed(ExampleBody), ExampleNow))
            .Reason.ShouldBe(NotificationRejectedException.Signature);
    }

    [Fact]
    public void A_previous_secret_alone_still_reads()
    {
        // The list is whatever is configured: clearing the current one first does not close the channel.
        using ServiceProvider rotating = Build(_server.Urls[0], secret: null, previous: Secret);
        IPaymentProvider provider = rotating.GetRequiredService<IPaymentChannels>().For("default");

        provider.ReadNotification(Signed(ExampleBody), ExampleNow).EventId.ShouldBe("evt_1");
    }

    [Fact]
    public void A_declined_notification_carries_its_reason()
    {
        Provider.ReadNotification(Signed(Declined("\"reason\":\"insufficient_funds\"")), ExampleNow)
            .Reason.ShouldBe("insufficient_funds");
    }

    [Fact]
    public void A_declined_notification_may_give_no_reason()
    {
        string body =
            "{\"eventId\":\"evt_3\",\"reference\":\"psp_1\",\"kind\":\"declined\",\"amountMinor\":4210," +
            "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}";

        Provider.ReadNotification(Signed(body), ExampleNow).Reason.ShouldBeNull();
    }

    [Fact]
    public void A_reason_outside_the_recordable_set_is_malformed()
    {
        Rejection(Signed(Declined("\"reason\":\"line\\u0007bell\"")), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
        Rejection(Signed(Declined($"\"reason\":\"{new string('r', ProviderLimits.MaxReasonLength + 1)}\"")), ExampleNow)
            .ShouldBe(NotificationRejectedException.Malformed);
    }

    [Theory]
    [InlineData("100000000000000000", false)]
    [InlineData("99999999999999999", true)]
    public void An_amount_the_log_could_not_hold_is_malformed(string minor, bool read)
    {
        // The column is PaymentAmounts' precision and scale; a row that overflowed it would be a 500 on every resend.
        string body =
            $"{{\"eventId\":\"evt_5\",\"reference\":\"psp_1\",\"kind\":\"authorised\",\"amountMinor\":{minor}," +
            "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\"}";

        if (read)
            Provider.ReadNotification(Signed(body), ExampleNow).Amount.ShouldBe(999_999_999_999_999.99m);
        else
            Rejection(Signed(body), ExampleNow).ShouldBe(NotificationRejectedException.Malformed);
    }

    [Fact]
    public void A_reason_on_a_kind_that_is_not_a_decline_is_ignored()
    {
        string body =
            "{\"eventId\":\"evt_4\",\"reference\":\"psp_1\",\"kind\":\"authorised\",\"amountMinor\":4210," +
            "\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\",\"reason\":\"line\\u0007bell\"}";

        Provider.ReadNotification(Signed(body), ExampleNow).Reason.ShouldBeNull();
    }

    private static string Declined(string reason) =>
        "{\"eventId\":\"evt_3\",\"reference\":\"psp_1\",\"kind\":\"declined\",\"amountMinor\":4210," +
        $"\"currency\":\"EUR\",\"occurredAt\":\"2026-12-04T10:00:00Z\",{reason}}}";

    private static StartRequest Start(decimal amount) =>
        new(PaymentIntentId.First(new OrderId(Order)).Key, Order, Guid.CreateVersion7(), amount, "EUR");

    private string Rejection(ProviderNotificationRequest request, DateTimeOffset now) =>
        Should.Throw<NotificationRejectedException>(() => Provider.ReadNotification(request, now)).Reason;

    private static ProviderNotificationRequest Signed(string body) =>
        Request(body, ExampleStamp, Sign(Secret, body));

    private static string Sign(string secret, string body) =>
        Convert.ToHexStringLower(NotificationSignature.Compute(secret, ExampleStamp, Encoding.UTF8.GetBytes(body)));

    private static ProviderNotificationRequest Request(string body, string stamp, string signature) =>
        Request(Encoding.UTF8.GetBytes(body), [stamp], [signature]);

    // Header names in another case than the protocol's, as a proxy may rewrite them.
    private static ProviderNotificationRequest Request(byte[] body, string[] stamps, string[] signatures)
    {
        Dictionary<string, IReadOnlyList<string>> headers = new() { ["content-type"] = ["application/json"] };
        if (stamps.Length > 0)
            headers["x-signature-timestamp"] = stamps;
        if (signatures.Length > 0)
            headers["x-signature"] = signatures;

        return new ProviderNotificationRequest(body, headers);
    }

    // Ahead of the simulator's own mappings, which load at priority one and above.
    private void Answers(string path, int status, string body, bool get = false)
    {
        IRequestBuilder request = WireMock.RequestBuilders.Request.Create().WithPath(path);
        _server
            .Given(get ? request.UsingGet() : request.UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(status).WithBody(body));
    }

    // PaymentChannelsTests' host sets no deadline, past which a starved server is asked again (§9.7).
    private static ServiceProvider Build(string baseUrl, string? secret, string? previous = null) =>
        PaymentChannelsTests.Build(
            new Dictionary<string, string?>
            {
                ["Payments:DefaultChannel"] = "default",
                ["Payments:Channels:default:BaseUrl"] = baseUrl,
                ["Payments:Channels:default:ApiKey"] = "not-a-real-key",
                ["Payments:Channels:default:NotificationSecret"] = secret,
                ["Payments:Channels:default:NotificationSecretPrevious"] = previous,
                ["Payments:Channels:default:ReturnUrl"] = "https://shop.example/orders/{orderId}",
                ["Payments:Channels:default:Description"] = "Order {orderId}",
                ["Payments:Channels:default:Locale"] = "en"
            });
}
