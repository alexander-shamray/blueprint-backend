using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Http.Resilience;
using Receipts.Application.Fiscal;
using Receipts.Infrastructure.Fiscal;
using Receipts.TestSupport;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;
using Response = WireMock.ResponseBuilders.Response;

namespace Receipts.Api.Tests;

/// <summary>The adapter over a real HTTP server loading the simulator's own mappings (§12.7, ADR-357).</summary>
public sealed class HttpFiscalChannelTests : IDisposable
{
    private const string Issued = """{"fiscalReference":"fsc-1","issuedAt":"2026-12-15T10:00:00+05:00"}""";

    // Loopback, not WireMock's default of every interface, which a workstation firewall stops to ask about.
    private readonly WireMockServer _server =
        WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

    private readonly ServiceProvider _provider;

    public HttpFiscalChannelTests()
    {
        _server.ReadStaticMappings(SimulatorMappings.Directory());

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Fiscal:BaseUrl"] = _server.Urls[0] + "/operator",
                ["Fiscal:ApiKey"] = ReceiptsApiFactory.LocalFiscalKey,
                ["Fiscal:SellerName"] = ReceiptsApiFactory.SellerName,
                ["Fiscal:SellerTaxId"] = ReceiptsApiFactory.SellerTaxId,
                [$"Fiscal:PaymentMeans:{FiscalSamples.Channel}"] = "bank-card"
            })
            .Build();

        ServiceCollection services = new();
        services.AddSingleton(configuration);
        services.AddFiscalChannel(configuration, new HostingEnvironment { EnvironmentName = Environments.Development });

        // The repeats without their waits, and a breaker one failing test cannot open for another's call.
        services.PostConfigure<HttpStandardResilienceOptions>(
            $"{FiscalHop.ClientName}-standard",
            o =>
            {
                o.Retry.Delay = TimeSpan.FromMilliseconds(1);
                o.CircuitBreaker.MinimumThroughput = int.MaxValue;
            });

        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task A_sale_is_stated_from_the_order_as_it_was_packed()
    {
        Answer(201, Issued);
        FiscalRequest request = FiscalSamples.Sale();

        await IssueAsync(request);

        JsonElement body = Sent();
        body.GetProperty("receiptId").GetGuid().ShouldBe(request.Receipt.Id.Value);
        body.GetProperty("orderId").GetGuid().ShouldBe(request.Receipt.Order.Value);
        body.GetProperty("kind").GetString().ShouldBe("sale");
        body.GetProperty("saleReference").ValueKind.ShouldBe(JsonValueKind.Null);
        body.GetProperty("dueAt").GetDateTimeOffset().ShouldBe(FiscalSamples.At);
        body.GetProperty("seller").GetRawText().ShouldBe("""{"name":"Example Shop","taxId":"000000000"}""");
        body.GetProperty("currency").GetString().ShouldBe("EUR");
        body.GetProperty("amountMinor").GetInt64().ShouldBe(9000);
        body.GetProperty("payments").GetRawText().ShouldBe(
            """[{"reference":"pay-1","amountMinor":9000,"channel":"card","means":"bank-card"}]""");

        JsonElement content = body.GetProperty("content");
        content.GetProperty("pricesIncludeTax").GetBoolean().ShouldBeTrue();
        content.GetProperty("subtotalMinor").GetInt64().ShouldBe(9200);
        content.GetProperty("discountMinor").GetInt64().ShouldBe(700);
        content.GetProperty("chargesMinor").GetInt64().ShouldBe(500);
        content.GetProperty("taxMinor").GetInt64().ShouldBe(1500);

        JsonElement line = content.GetProperty("lines").EnumerateArray().ShouldHaveSingleItem();
        line.GetProperty("productId").GetGuid().ShouldBe(request.Content!.Lines[0].ProductId);
        line.GetProperty("name").GetString().ShouldBe("Apples");
        line.GetProperty("quantity").GetDecimal().ShouldBe(1.25m);
        line.GetProperty("unit").GetString().ShouldBe("KGM");
        line.GetProperty("unitPriceMinor").GetInt64().ShouldBe(7360);
        line.GetProperty("amountMinor").GetInt64().ShouldBe(9200);
        line.GetProperty("discountMinor").GetInt64().ShouldBe(700);
        line.GetProperty("taxCategory").GetString().ShouldBe("standard");
        line.GetProperty("taxRate").GetDecimal().ShouldBe(0.2m);
        line.GetProperty("taxMinor").GetInt64().ShouldBe(1417);

        JsonElement charge = content.GetProperty("charges").EnumerateArray().ShouldHaveSingleItem();
        charge.GetProperty("kind").GetString().ShouldBe("delivery");
        charge.GetProperty("amountMinor").GetInt64().ShouldBe(500);
        charge.GetProperty("discountMinor").GetInt64().ShouldBe(0);
        charge.GetProperty("taxCategory").GetString().ShouldBe("standard");
        charge.GetProperty("taxRate").GetDecimal().ShouldBe(0.2m);
        charge.GetProperty("taxMinor").GetInt64().ShouldBe(83);
    }

    [Fact]
    public async Task The_call_carries_the_receipts_key_and_the_channels()
    {
        FiscalRequest request = FiscalSamples.Sale();
        Answer(201, Issued);

        await IssueAsync(request);

        var sent = _server.LogEntries.ShouldHaveSingleItem().RequestMessage!;
        sent.AbsolutePath.ShouldBe("/operator/v1/receipts", "a path in the configured address is kept");
        sent.Headers!["Idempotency-Key"].ShouldHaveSingleItem().ShouldBe($"receipt:{request.Receipt.Id}");
        sent.Headers["Authorization"].ShouldHaveSingleItem().ShouldBe($"Bearer {ReceiptsApiFactory.LocalFiscalKey}");
    }

    [Fact]
    public async Task A_refund_of_less_goes_by_amount_against_the_sale()
    {
        Answer(201, Issued);

        await IssueAsync(FiscalSamples.Refund(5m));

        JsonElement body = Sent();
        body.GetProperty("kind").GetString().ShouldBe("refund");
        body.GetProperty("saleReference").GetString().ShouldBe("fsc-sale");
        body.GetProperty("amountMinor").GetInt64().ShouldBe(500);
        body.GetProperty("content").ValueKind.ShouldBe(JsonValueKind.Null);
        body.GetProperty("refundedLines").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_refund_of_less_that_names_a_line_states_what_goes_back_of_it()
    {
        Answer(201, Issued);
        FiscalRequest request = FiscalSamples.Refund(5m, ofTheLine: 0.25m);

        await IssueAsync(request);

        JsonElement body = Sent();
        body.GetProperty("content").ValueKind.ShouldBe(JsonValueKind.Null);
        JsonElement line = body.GetProperty("refundedLines").EnumerateArray().ShouldHaveSingleItem();
        line.GetProperty("productId").GetGuid().ShouldBe(request.Returned[0].Line.ProductId);
        line.GetProperty("name").GetString().ShouldBe("Apples");
        line.GetProperty("quantity").GetDecimal().ShouldBe(0.25m);
        line.GetProperty("unit").GetString().ShouldBe("KGM");
        line.GetProperty("unitPriceMinor").GetInt64().ShouldBe(7360);
        line.GetProperty("amountMinor").GetInt64().ShouldBe(500);
        line.GetProperty("taxCategory").GetString().ShouldBe("standard");
        line.GetProperty("taxRate").GetDecimal().ShouldBe(0.2m);
    }

    [Fact]
    public async Task An_amount_is_in_its_currencys_own_minor_units()
    {
        Answer(201, Issued);

        await IssueAsync(FiscalSamples.Sale(currency: "JPY") with { Content = null });

        Sent().GetProperty("amountMinor").GetInt64().ShouldBe(90);
    }

    [Fact]
    public async Task A_line_in_a_fraction_of_a_minor_unit_is_never_cut_short()
    {
        // 73.60 is no amount in yen, so nothing true can be said to the channel.
        await Should.ThrowAsync<InvalidOperationException>(() => IssueAsync(FiscalSamples.Sale(currency: "JPY")));

        _server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_issued_receipt_is_read_as_the_operators_record()
    {
        Answer(
            201,
            """
            {"fiscalReference":"fsc-1","issuedAt":"2026-12-15T10:00:00+05:00",
             "verificationUrl":"https://fiscal.example.test/1","verificationCode":"code","unnamed":1}
            """);

        FiscalAnswer.Issued answer =
            (await IssueAsync(FiscalSamples.Sale())).ShouldBeOfType<FiscalAnswer.Issued>();

        answer.Record.Reference.ShouldBe("fsc-1");
        answer.Record.IssuedAt.ShouldBe(new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero));
        answer.Record.VerificationUrl.ShouldBe("https://fiscal.example.test/1");
        answer.Record.VerificationCode.ShouldBe("code");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("""{"fiscalReference":"","issuedAt":"2026-12-15T10:00:00Z"}""")]
    [InlineData("""{"fiscalReference":"fsc-1"}""")]
    [InlineData("""{"fiscalReference":"fsc-1","issuedAt":"2026-12-15T10:00:00"}""")]
    [InlineData("""{"fiscalReference":"f\n1","issuedAt":"2026-12-15T10:00:00Z"}""")]
    [InlineData("""{"fiscalReference":"f","issuedAt":"2026-12-15T10:00:00Z","verificationUrl":"http://a.test"}""")]
    [InlineData("""{"fiscalReference":"f","issuedAt":"2026-12-15T10:00:00Z","verificationUrl":"https://u:p@a.test"}""")]
    [InlineData("""{"fiscalReference":"f","issuedAt":"2026-12-15T10:00:00Z","verificationUrl":"javascript:a"}""")]
    public async Task A_201_that_breaks_its_schema_is_no_receipt(string body)
    {
        Answer(201, body);

        await Should.ThrowAsync<FiscalChannelUnavailableException>(() => IssueAsync(FiscalSamples.Sale()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"reason":"Not A Code"}""")]
    [InlineData("<html></html>")]
    public async Task A_422_with_no_reason_is_no_refusal(string body)
    {
        // A proxy's own 422 must not end a receipt that nobody at the operator has read.
        Answer(422, body);

        await Should.ThrowAsync<FiscalChannelUnavailableException>(() => IssueAsync(FiscalSamples.Sale()));
    }

    [Theory]
    [InlineData(200, 1)]
    [InlineData(202, 1)]
    [InlineData(302, 1)]
    [InlineData(400, 1)]
    [InlineData(401, 1)]
    [InlineData(409, 1)]
    [InlineData(429, 2)]
    [InlineData(500, 2)]
    public async Task Any_other_status_is_no_answer_yet(int status, int requests)
    {
        // The same body throughout, so it is the status that is read.
        Answer(status, Issued);

        await Should.ThrowAsync<FiscalChannelUnavailableException>(() => IssueAsync(FiscalSamples.Sale()));

        _server.LogEntries.Count.ShouldBe(requests);
        _server.LogEntries
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
            .Distinct()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_answer_over_the_bound_is_refused_unread()
    {
        Answer(201, Issued.TrimEnd('}') + $",\"padding\":\"{new string('a', FiscalHop.MaxAnswerBytes)}\"}}");

        await Should.ThrowAsync<FiscalChannelUnavailableException>(() => IssueAsync(FiscalSamples.Sale()));
    }

    // Any answer at the top priority, whatever the simulator's mappings say; the prefix is the configured path.
    private void Answer(int status, string body) =>
        _server
            .Given(Request.Create().WithPath("/operator/v1/receipts").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response.Create()
                    .WithStatusCode(status)
                    .WithHeader("Content-Type", "application/json")
                    .WithHeader("Location", "/v1/receipts")
                    .WithBody(body));

    private JsonElement Sent()
    {
        using JsonDocument body =
            JsonDocument.Parse(_server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!);

        return body.RootElement.Clone();
    }

    private Task<FiscalAnswer> IssueAsync(FiscalRequest request) =>
        _provider
            .GetRequiredService<FiscalChannels>()
            .For(FiscalRoutes.Default)
            .IssueAsync(request, TestContext.Current.CancellationToken);
}
