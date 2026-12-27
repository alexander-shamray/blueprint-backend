using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-249's provider side over the simulator's mappings and log, reporting to a stub ingress.</summary>
public sealed class ProviderSideTests : IDisposable
{
    private const string Secret = PaymentsApiFactory.LocalNotificationSecret;

    private readonly WireMockServer _simulator = WireMockServer.Start(
        new WireMockServerSettings { Urls = ["http://127.0.0.1:0"], StartAdminInterface = true });

    private readonly WireMockServer _ingress =
        WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

    private readonly HttpClient _toSimulator;
    private readonly HttpClient _toIngress;

    public ProviderSideTests()
    {
        _simulator.ReadStaticMappings(SimulatorMappings.Directory());
        _toSimulator = new HttpClient { BaseAddress = new Uri(_simulator.Urls[0] + "/") };
        _toIngress = new HttpClient { BaseAddress = new Uri(_ingress.Urls[0] + "/") };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _toSimulator.Dispose();
        _toIngress.Dispose();
        _simulator.Stop();
        _ingress.Stop();
    }

    [Fact]
    public async Task Authorising_reports_the_newest_waiting_start_signed_with_its_money_and_pins_its_read()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await OpenAsync("k1", 4203);
        await OpenAsync("k2", 4304);
        await OpenAsync("k3", 4210);

        (await RunAsync("authorise")).ShouldBe(SimulatorCommand.Taken);

        using JsonDocument sent = Sent();
        sent.RootElement.GetProperty("reference").GetString().ShouldBe("psp_04_k2");
        sent.RootElement.GetProperty("kind").GetString().ShouldBe(ProviderSide.Authorised);
        sent.RootElement.GetProperty("amountMinor").GetInt64().ShouldBe(4304);
        sent.RootElement.GetProperty("currency").GetString().ShouldBe("EUR");
        sent.RootElement.TryGetProperty("reason", out _).ShouldBeFalse();

        using JsonDocument read = await ReadAsync("psp_04_k2");
        read.RootElement.GetProperty("status").GetString().ShouldBe(ProviderSide.Authorised);
        read.RootElement.GetProperty("authorisedMinor").GetInt64().ShouldBe(4304);
        (await ReadAsync("psp_03_k1")).RootElement.GetProperty("status").GetString().ShouldBe("pending");
    }

    [Fact]
    public async Task The_signature_is_the_protocols_over_the_stamp_and_the_bytes_sent()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await OpenAsync("k1", 4203);

        (await RunAsync("authorise")).ShouldBe(SimulatorCommand.Taken);

        IRequestMessage request = _ingress.LogEntries.Single().RequestMessage.ShouldNotBeNull();
        request.Path.ShouldBe("/v1/payments/notifications/default");
        string stamp = request.Headers![NotificationSigner.TimestampHeader].Single();
        request.Headers[NotificationSigner.SignatureHeader].Single()
            .ShouldBe(NotificationSigner.Sign(Secret, stamp, Encoding.UTF8.GetBytes(request.Body!)));
    }

    [Fact]
    public async Task An_ingress_under_a_path_is_called_under_that_path()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await OpenAsync("k1", 4203);
        using HttpClient underAPath = new() { BaseAddress = new Uri(_ingress.Urls[0] + "/edge/") };
        ProviderSide side = new(_toSimulator, underAPath, PaymentsApiFactory.Channel, Secret);

        await SimulatorCommand.RunAsync(
            side,
            new CommandLine(ProviderSide.Authorised, null, null),
            TextWriter.Null,
            TextWriter.Null,
            Ct);

        _ingress.LogEntries.Single().RequestMessage.ShouldNotBeNull().Path
            .ShouldBe("/edge/v1/payments/notifications/default");
    }

    [Fact]
    public void The_time_is_written_the_same_under_every_culture()
    {
        CultureInfo current = CultureInfo.CurrentCulture;
        CultureInfo other = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        other.DateTimeFormat.TimeSeparator = ".";
        try
        {
            CultureInfo.CurrentCulture = other;

            using JsonDocument body = JsonDocument.Parse(
                NotificationSigner.Body("evt_1", "psp_1", ProviderSide.Authorised));

            body.RootElement.GetProperty("occurredAt").GetString().ShouldNotBeNull()
                .ShouldMatch(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$");
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }
    }

    [Fact]
    public async Task A_decline_by_reference_carries_its_reason_and_pins_a_declined_read()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await OpenAsync("k1", 4203);
        await OpenAsync("k2", 4304);

        (await RunAsync("decline", "--reference", "psp_03_k1", "--reason", "card_declined"))
            .ShouldBe(SimulatorCommand.Taken);

        using JsonDocument sent = Sent();
        sent.RootElement.GetProperty("reference").GetString().ShouldBe("psp_03_k1");
        sent.RootElement.GetProperty("kind").GetString().ShouldBe(ProviderSide.Declined);
        sent.RootElement.GetProperty("reason").GetString().ShouldBe("card_declined");

        using JsonDocument read = await ReadAsync("psp_03_k1");
        read.RootElement.GetProperty("status").GetString().ShouldBe(ProviderSide.Declined);
        read.RootElement.GetProperty("authorisedMinor").GetInt64().ShouldBe(0);
    }

    [Fact]
    public async Task An_answer_other_than_204_fails_and_leaves_the_read_pending()
    {
        IngressAnswers(HttpStatusCode.Conflict);
        await OpenAsync("k1", 4203);

        (await RunAsync("authorise")).ShouldBe(SimulatorCommand.NotTaken);

        _ingress.LogEntries.Count.ShouldBe(1);
        (await ReadAsync("psp_03_k1")).RootElement.GetProperty("status").GetString().ShouldBe("pending");
    }

    [Fact]
    public async Task A_pin_that_fails_after_a_204_still_reports_the_notification_taken()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await OpenAsync("k1", 4203);
        using HttpClient refusesPins = new(new RefusingPins(new HttpClientHandler()))
        {
            BaseAddress = _toSimulator.BaseAddress
        };
        ProviderSide side = new(refusesPins, _toIngress, PaymentsApiFactory.Channel, Secret);

        (await SimulatorCommand.RunAsync(
                side,
                new CommandLine(ProviderSide.Authorised, null, null),
                TextWriter.Null,
                TextWriter.Null,
                Ct))
            .ShouldBe(SimulatorCommand.Taken);

        _ingress.LogEntries.Count.ShouldBe(1);
        (await ReadAsync("psp_03_k1")).RootElement.GetProperty("status").GetString().ShouldBe("pending");
    }

    [Fact]
    public async Task A_log_that_is_not_the_simulators_fails_rather_than_crashing()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        using HttpClient notJson = new(new AnswersEverything("<html>not the simulator</html>"))
        {
            BaseAddress = _toSimulator.BaseAddress
        };
        ProviderSide side = new(notJson, _toIngress, PaymentsApiFactory.Channel, Secret);

        (await SimulatorCommand.RunAsync(
                side,
                new CommandLine(ProviderSide.Authorised, null, null),
                TextWriter.Null,
                TextWriter.Null,
                Ct))
            .ShouldBe(SimulatorCommand.NotTaken);

        _ingress.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SimulatorCommand.SimulatorKey, "not an address")]
    [InlineData(SimulatorCommand.PaymentsKey, "ftp://localhost/")]
    public async Task An_address_it_cannot_call_is_usage(string key, string value) =>
        (await SimulatorCommand.RunAsync(
                ["authorise"],
                name => name == key ? value : null,
                TextWriter.Null,
                TextWriter.Null,
                Ct))
            .ShouldBe(SimulatorCommand.Usage);

    [Fact]
    public async Task With_no_start_waiting_on_its_payer_nothing_is_sent()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await OpenAsync("k1", 4210);

        (await RunAsync("authorise")).ShouldBe(SimulatorCommand.NotTaken);
        (await RunAsync("authorise", "--reference", "psp_03_never")).ShouldBe(SimulatorCommand.NotTaken);

        _ingress.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refund_verdict_reports_the_newest_accepted_refund_with_its_id_and_money_and_pins_its_read()
    {
        // ADR-258: the mappings answer an 08 refund 202 and say no more; the console is the provider's later word.
        IngressAnswers(HttpStatusCode.NoContent);
        Guid older = Guid.CreateVersion7();
        Guid newer = Guid.CreateVersion7();
        await RefundAsync("psp_08_k1", older, 1000);
        await RefundAsync("psp_08_k2", newer, 525);
        await RefundAsync("psp_10_k3", Guid.CreateVersion7(), 4210, HttpStatusCode.Created);

        (await RunAsync("refund-succeeded")).ShouldBe(SimulatorCommand.Taken);

        using JsonDocument sent = Sent();
        sent.RootElement.GetProperty("reference").GetString().ShouldBe("psp_08_k2");
        sent.RootElement.GetProperty("kind").GetString().ShouldBe(ProviderSide.RefundSucceeded);
        sent.RootElement.GetProperty("refundId").GetGuid().ShouldBe(newer);
        sent.RootElement.GetProperty("amountMinor").GetInt64().ShouldBe(525);

        using JsonDocument read = await ReadAsync("psp_08_k2");
        JsonElement listed = read.RootElement.GetProperty("refunds").EnumerateArray().ShouldHaveSingleItem();
        listed.GetProperty("refundId").GetGuid().ShouldBe(newer);
        listed.GetProperty("status").GetString().ShouldBe("succeeded");
        listed.GetProperty("amountMinor").GetInt64().ShouldBe(525);
        read.RootElement.GetProperty("status").GetString()
            .ShouldBe(ProviderSide.Authorised, "the read is otherwise kept");
        using JsonDocument other = await ReadAsync("psp_08_k1");
        other.RootElement.GetProperty("refunds").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_refund_named_by_its_id_fails_and_a_second_refund_of_the_payment_keeps_the_first_in_the_read()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();
        await RefundAsync("psp_08_k1", first, 1000);
        await RefundAsync("psp_08_k1", second, 525);

        (await RunAsync("refund-succeeded", "--refund", first.ToString())).ShouldBe(SimulatorCommand.Taken);
        (await RunAsync("refund-failed", "--refund", second.ToString())).ShouldBe(SimulatorCommand.Taken);

        using JsonDocument read = await ReadAsync("psp_08_k1");
        read.RootElement.GetProperty("refunds").EnumerateArray()
            .Select(r => (r.GetProperty("refundId").GetGuid(), r.GetProperty("status").GetString()))
            .ShouldBe([(first, "succeeded"), (second, "failed")]);
        _ingress.LogEntries.Count.ShouldBe(2);
    }

    [Fact]
    public async Task With_no_refund_accepted_nothing_is_sent()
    {
        IngressAnswers(HttpStatusCode.NoContent);
        await RefundAsync("psp_10_k1", Guid.CreateVersion7(), 4210, HttpStatusCode.Created);

        (await RunAsync("refund-succeeded")).ShouldBe(SimulatorCommand.NotTaken);
        (await RunAsync("refund-failed", "--refund", Guid.CreateVersion7().ToString()))
            .ShouldBe(SimulatorCommand.NotTaken);

        _ingress.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData]
    [InlineData("approve")]
    [InlineData("refund-succeeded", "--refund", "not-an-id")]
    [InlineData("refund-failed", "--reference", "psp_08_k1")]
    [InlineData("refund-failed", "--reason", "refused")]
    [InlineData("authorise", "--refund", "0198c1f2-0000-7000-8000-000000000001")]
    [InlineData("authorise", "--reason", "card_declined")]
    [InlineData("decline", "--reason")]
    [InlineData("decline", "--reference", "a", "--reference", "b")]
    [InlineData("authorise", "--colour", "blue")]
    public void A_line_it_does_not_take_is_usage(params string[] args) =>
        SimulatorCommand.Parse(args).ShouldBeNull();

    private async Task<int> RunAsync(params string[] args)
    {
        ProviderSide side = new(_toSimulator, _toIngress, PaymentsApiFactory.Channel, Secret);
        CommandLine line = SimulatorCommand.Parse(args).ShouldNotBeNull();

        return await SimulatorCommand.RunAsync(side, line, TextWriter.Null, TextWriter.Null, Ct);
    }

    // The simulator's admin API answering every new mapping 500, as a server that went away would.
    private sealed class RefusingPins(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            request.Method == HttpMethod.Post
            && request.RequestUri!.AbsolutePath.EndsWith("/mappings", StringComparison.Ordinal)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
                : base.SendAsync(request, ct);
    }

    // Whatever is asked, a 200 with the same body: a port that is something other than the simulator.
    private sealed class AnswersEverything(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    private void IngressAnswers(HttpStatusCode status) =>
        _ingress
            .Given(Request.Create().WithPath("/v1/payments/notifications/*").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(status));

    // A start as the adapter sends one; the key is the reference's tail, as the mappings template it.
    private async Task OpenAsync(string key, long amountMinor)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "v2/payments")
        {
            Content = new StringContent(
                $"{{\"orderId\":\"{Guid.NewGuid()}\",\"payerId\":\"{Guid.NewGuid()}\"," +
                $"\"amountMinor\":{amountMinor},\"currency\":\"EUR\"}}",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Add("Idempotency-Key", key);
        using HttpResponseMessage response = await _toSimulator.SendAsync(request, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // A refund as the adapter sends one, which the mappings answer by the reference alone.
    private async Task RefundAsync(
        string reference,
        Guid refundId,
        long amountMinor,
        HttpStatusCode answer = HttpStatusCode.Accepted)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"v2/payments/{reference}/refunds")
        {
            Content = new StringContent(
                $"{{\"refundId\":\"{refundId}\",\"amountMinor\":{amountMinor},\"currency\":\"EUR\"," +
                "\"reason\":\"operator_refund\"}",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Add("Idempotency-Key", $"refund:{refundId}");
        using HttpResponseMessage response = await _toSimulator.SendAsync(request, Ct);
        response.StatusCode.ShouldBe(answer);
    }

    private JsonDocument Sent() =>
        JsonDocument.Parse(_ingress.LogEntries.Single().RequestMessage.ShouldNotBeNull().Body!);

    private async Task<JsonDocument> ReadAsync(string reference) =>
        JsonDocument.Parse(await _toSimulator.GetStringAsync($"v2/payments/{reference}", Ct));
}
