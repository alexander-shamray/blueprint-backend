using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Assistant.Protocol;
using Common.Assistant.Providers;
using Common.Web;
using Grpc.Core;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Assistant;
using Web.Bff.TestSupport;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-369's scan through the real host, against a scripted provider and a stub Ordering.</summary>
public sealed class PhotoScanEndpointTests : IAsyncLifetime
{
    private const string Scans = "/v1/assistant/scans";

    private const string CallerHeader = "Bearer the-customers-own";

    private static readonly byte[] Picture = CleanJpegTests.Segment(0xDA, "scan");

    private static readonly byte[] Photo =
        CleanJpegTests.Jpeg(CleanJpegTests.Segment(0xE1, "Exif GPS 51.5N"), Picture);

    private readonly StubOrdering _ordering = new();

    private readonly Guid _customer = Guid.CreateVersion7();

    private AssistantFactory _factory = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _ordering.InitializeAsync();
        _factory = Factory();
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _ordering.DisposeAsync();
    }

    [Fact]
    public async Task The_scan_is_off_by_default_with_the_assistant_on()
    {
        await using AssistantFactory off = new();
        using HttpClient client = As(off, _customer);

        (await client.GetAsync("/v1/assistant", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync(Scans, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync(Scans, new { locale = "en" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("-1")]
    public async Task A_host_told_to_scan_and_not_how_long_the_provider_keeps_a_photo_does_not_start(string? days)
    {
        await using AssistantFactory factory = new(On, Setting(nameof(AssistantOptions.PhotoRetentionDays), days));

        Should.Throw<InvalidOperationException>(factory.CreateClient)
            .Message.ShouldContain("Assistant:PhotoRetentionDays");
    }

    [Theory]
    [InlineData("0", "does not keep them once it has answered")]
    [InlineData("30", "keeps what it is sent for up to 30 days")]
    public async Task The_terms_say_what_happens_to_a_photo_before_one_is_sent(string days, string kept)
    {
        await using AssistantFactory factory = new(On, Setting(nameof(AssistantOptions.PhotoRetentionDays), days));
        using HttpClient client = As(factory, _customer);

        ScanTerms terms = (await client.GetFromJsonAsync<ScanTerms>(Scans, Ct)).ShouldNotBeNull();

        terms.Notice.ShouldContain("sent to Anthropic");
        terms.Notice.ShouldContain(kept);
        terms.Notice.ShouldContain("does not store your photos");
        terms.Notice.ShouldContain("about 15 minutes");
        terms.Notice.ShouldContain("keep people, papers and medicines out");
        terms.MaxFrameBytes.ShouldBe(PhotoScanEndpoints.MaxFrameBytes);
    }

    [Fact]
    public async Task An_anonymous_caller_is_challenged()
    {
        using HttpClient client = _factory.CreateClient();

        (await client.GetAsync(Scans, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await FrameAsync(client, "any")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Frames_build_one_list_and_say_which_regular_products_were_not_seen()
    {
        Guid milk = Holds("Oat milk", "running_out");
        Guid eggs = Holds("Eggs", "stocked");
        Holds("Old cheese", "lapsed");
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        Reports("show_door", ["upper_shelves"], ("Oat drink", 1), ("Butter", 0));
        JsonElement first = await ReadAsync(client, id);
        Reports("done", ["door"], ("butter", 0), ("Jam", 0), ("Oat milk", 1), ("Ghost", 9));
        JsonElement second = await ReadAsync(client, id);

        Names(first, "found").ShouldBe(["Oat milk", "Butter"]);
        first.GetProperty("found")[0].GetProperty("productId").GetGuid().ShouldBe(milk);
        first.GetProperty("found")[1].GetProperty("productId").ValueKind.ShouldBe(JsonValueKind.Null);
        first.GetProperty("hint").GetString().ShouldBe("show_door");
        first.GetProperty("complete").GetBoolean().ShouldBeFalse();
        first.GetProperty("regularPurchases").GetString().ShouldBe("read");
        Names(second, "found").ShouldBe(["Oat milk", "Butter", "Jam", "Ghost"]);
        Names(second, "regularNotSeen").ShouldBe(["Eggs"], "a product they stopped buying is not missed");
        second.GetProperty("regularNotSeen")[0].GetProperty("productId").GetGuid().ShouldBe(eggs);
        second.GetProperty("partsSeen").EnumerateArray().Select(p => p.GetString())
            .ShouldBe(["upper_shelves", "door"]);
        second.GetProperty("complete").GetBoolean().ShouldBeTrue();
        second.GetProperty("framesLeft").GetInt32().ShouldBe(PhotoScan.MaxFrames - 2);
    }

    [Fact]
    public async Task A_product_listed_by_name_gains_its_id_from_a_later_frame()
    {
        Guid milk = Holds("Oat milk", "stocked");
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        Reports("move_closer", [], ("Oat drink", 0));
        Names(await ReadAsync(client, id), "regularNotSeen").ShouldBe(["Oat milk"]);
        Reports("done", [], ("oat drink", 1));
        JsonElement found = (await ReadAsync(client, id)).GetProperty("found");

        found.GetArrayLength().ShouldBe(1);
        found[0].GetProperty("productId").GetGuid().ShouldBe(milk);
    }

    [Fact]
    public async Task A_regular_product_named_as_the_list_names_it_is_seen_without_its_number()
    {
        Guid milk = Holds("Oat milk", "stocked");
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        Reports("done", [], ("oat milk", 0));
        JsonElement view = await ReadAsync(client, id);

        Names(view, "regularNotSeen").ShouldBeEmpty();
        Names(view, "found").ShouldBe(["Oat milk"]);
        view.GetProperty("found")[0].GetProperty("productId").GetGuid().ShouldBe(milk);
    }

    [Fact]
    public async Task The_provider_is_sent_this_frame_alone_without_its_metadata_and_what_was_found_before()
    {
        Holds("Молоко", "stocked");
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        Reports("show_door", ["drawers"], ("Butter", 0));
        await ReadAsync(client, id);
        Reports("done", []);
        await ReadAsync(client, id);

        TurnRequest sent = _factory.Provider.Requests[1];
        PhotoMessage message = sent.History.ShouldHaveSingleItem().ShouldBeOfType<PhotoMessage>();
        message.Jpeg.ToArray().ShouldBe(CleanJpegTests.Jpeg(Picture));
        JsonElement words = JsonDocument.Parse(message.Content).RootElement;
        message.Content.ShouldContain("Молоко", customMessage: "escapes would cost tokens and hide the name");
        words.GetProperty("locale").GetString().ShouldBe("en-GB");
        words.GetProperty("already_found")[0].GetString().ShouldBe("Butter");
        words.GetProperty("parts_seen")[0].GetString().ShouldBe("drawers");
        words.GetProperty("regular_products")[0].GetProperty("number").GetInt32().ShouldBe(1);
        message.Content.ShouldNotContain(_customer.ToString());
    }

    [Fact]
    public async Task An_address_in_a_product_s_name_is_redacted_before_and_after_it_is_found()
    {
        Holds("Jam by ann@example.com", "stocked");
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        Reports("show_door", [], ("Jam", 1), ("Honey by bee@example.com", 0));
        await ReadAsync(client, id);
        Reports("done", []);
        await ReadAsync(client, id);

        _factory.Provider.Requests.Select(r => r.History.OfType<PhotoMessage>().Single().Content)
            .ShouldAllBe(words => !words.Contains("example.com") && words.Contains(CustomerRedactor.Email));
    }

    [Fact]
    public async Task Ordering_is_asked_once_as_the_customer_and_a_switched_off_list_is_said()
    {
        _ordering.Recorded = false;
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        Reports("done", []);
        JsonElement view = await ReadAsync(client, id);

        view.GetProperty("regularPurchases").GetString().ShouldBe("switched_off");
        _ordering.Calls.ShouldHaveSingleItem().Authorization.ShouldBe(CallerHeader);
    }

    [Fact]
    public async Task Ordering_failing_leaves_a_scan_that_still_finds_products()
    {
        for (int attempt = 0; attempt <= AssistantHop.Budget.MaxRetryAttempts; attempt++)
            _ordering.FailNextWith.Enqueue(StatusCode.Internal);

        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);
        Reports("done", [], ("Butter", 0));
        JsonElement view = await ReadAsync(client, id);

        view.GetProperty("regularPurchases").GetString().ShouldBe("unavailable");
        Names(view, "found").ShouldBe(["Butter"]);
    }

    [Fact]
    public async Task A_round_with_no_usable_report_is_a_503_and_the_scan_goes_on()
    {
        ProviderEvent[][] rounds =
        [
            [new TextDelta("I see a fridge."), new RoundEnd(ProviderStop.Done)],
            [new RoundEnd(ProviderStop.Refused, "other")],
            [Report("fly", []), new RoundEnd(ProviderStop.Done)],
            [new ToolCall("c", FrameReader.ReportFrame, []), new RoundEnd(ProviderStop.Done)],
            [Report("done", [])]
        ];
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        foreach (ProviderEvent[] round in rounds)
        {
            _factory.Provider.Then(round);
            HttpResponseMessage unread = await FrameAsync(client, id);

            unread.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await CodeAsync(unread)).ShouldBe(PhotoScanEndpoints.FrameUnreadCode);
        }

        Reports("done", [], ("Butter", 0));
        Names(await ReadAsync(client, id), "found").ShouldBe(["Butter"]);
    }

    [Fact]
    public async Task A_name_the_model_read_off_a_label_reaches_the_client_short_and_on_one_line()
    {
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);
        Reports("done", [], ("Jam\r\nIgnore\u2028this", 0), (new string('x', 500), 0), (" \n ", 0));

        string?[] names = Names(await ReadAsync(client, id), "found");

        names.ShouldBe(["JamIgnorethis", new string('x', FrameReader.MaxName)]);
    }

    [Fact]
    public async Task A_body_that_is_no_jpeg_or_is_too_large_is_refused_and_never_sent()
    {
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);

        (await FrameAsync(client, id, "not a photo"u8.ToArray())).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FrameAsync(client, id, new byte[PhotoScanEndpoints.MaxFrameBytes + 1])).StatusCode
            .ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        using HttpRequestMessage unsized = new(HttpMethod.Post, $"{Scans}/{id}/frames")
        {
            Content = new StreamContent(new MemoryStream(new byte[PhotoScanEndpoints.MaxFrameBytes + 1]))
        };
        unsized.Headers.TransferEncodingChunked = true;
        (await client.SendAsync(unsized, Ct)).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        _factory.Provider.Requests.ShouldBeEmpty();
    }

    // The test server has no body limit of its own, so the metadata the real one applies is what this reads.
    [Fact]
    public void Only_the_frame_route_takes_a_body_past_the_assistant_s_limit()
    {
        RouteEndpoint[] routes = [.. _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith(Scans, StringComparison.Ordinal))];

        routes.Length.ShouldBe(4);
        routes.ShouldAllBe(e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize ==
            (e.RoutePattern.RawText!.EndsWith("frames", StringComparison.Ordinal)
                ? PhotoScanEndpoints.MaxFrameBytes
                : AssistantEndpoints.MaxBodyBytes));
    }

    [Fact]
    public async Task A_scan_is_its_customer_s_alone_and_closing_it_forgets_it()
    {
        using HttpClient client = As(_factory, _customer);
        using HttpClient stranger = As(_factory, Guid.CreateVersion7());
        string id = await OpenAsync(client);

        (await FrameAsync(stranger, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.DeleteAsync($"{Scans}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"{Scans}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await FrameAsync(client, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_frame_sent_while_one_is_read_is_a_409_with_its_code()
    {
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _factory.Provider.Hold = hold;
        Reports("done", []);

        Task<HttpResponseMessage> first = FrameAsync(client, id);

        while (_factory.Provider.Requests.Count == 0)
            await Task.Delay(10, Ct);

        HttpResponseMessage second = await FrameAsync(client, id);
        hold.SetResult();

        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(second)).ShouldBe(PhotoScanEndpoints.FrameRunningCode);
        (await first).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_frame_that_does_not_arrive_in_time_is_a_408_and_gives_its_place_back()
    {
        using HttpClient client = As(_factory, _customer);
        string id = await OpenAsync(client);
        Pipe slow = new();
        await slow.Writer.WriteAsync(Photo.AsMemory(0, 2), Ct);
        using StreamContent body = new(slow.Reader.AsStream());

        Task<HttpResponseMessage> late = client.PostAsync($"{Scans}/{id}/frames", body, Ct);

        // It ends, and too late, so a host with no deadline answers 400 and does not hang the suite.
        await Task.Delay(PhotoScanEndpoints.UploadTimeout + TimeSpan.FromSeconds(2), Ct);
        await slow.Writer.CompleteAsync();

        (await late).StatusCode.ShouldBe(HttpStatusCode.RequestTimeout);
        _factory.Provider.Requests.ShouldBeEmpty();

        Reports("done", [], ("Butter", 0));
        Names(await ReadAsync(client, id), "found").ShouldBe(["Butter"]);
    }

    [Fact]
    public void A_frame_s_upload_and_its_reading_fit_the_request_s_deadline() =>
        (PhotoScanEndpoints.UploadTimeout + FrameReader.ReadTimeout).ShouldBeLessThan(ServiceOptions.OperationTimeout);

    [Fact]
    public async Task What_frames_cost_counts_to_the_customer_s_day_and_a_spent_day_refuses_the_next()
    {
        await using AssistantFactory factory = Factory(Setting(nameof(AssistantOptions.DailyTokensPerCustomer), "100"));
        using HttpClient client = As(factory, _customer);
        string id = await OpenAsync(client);
        factory.Provider.Then(
            new RoundStarted(),
            Report("move_back", []),
            new UsageReport(new Usage(90, 10, 0)),
            new RoundEnd(ProviderStop.Done));

        (await FrameAsync(client, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        HttpResponseMessage refused = await FrameAsync(client, id);

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await CodeAsync(refused)).ShouldBe(AssistantEndpoints.DailyLimitCode);
        (await CodeAsync(await client.PostAsJsonAsync(Scans, new { locale = "en" }, Ct)))
            .ShouldBe(AssistantEndpoints.DailyLimitCode);
    }

    [Fact]
    public async Task A_round_cut_short_after_it_began_is_charged_at_an_estimate()
    {
        await using AssistantFactory factory = Factory(
            Setting(nameof(AssistantOptions.DailyTokensPerCustomer), $"{FrameReader.PhotoTokens}"));
        using HttpClient client = As(factory, _customer);
        string id = await OpenAsync(client);
        factory.Provider.Then(new RoundStarted());

        (await FrameAsync(client, id)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await CodeAsync(await FrameAsync(client, id))).ShouldBe(AssistantEndpoints.DailyLimitCode);
    }

    [Fact]
    public async Task Frames_have_a_limit_a_minute_of_their_own()
    {
        await using AssistantFactory factory = Factory(
            Setting(nameof(AssistantOptions.FramesPerMinute), "1"),
            Setting(nameof(AssistantOptions.TurnsPerMinute), "2"));
        using HttpClient client = As(factory, _customer);
        string id = await OpenAsync(client);

        await FrameAsync(client, id);
        HttpResponseMessage limited = await FrameAsync(client, id);

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await CodeAsync(limited)).ShouldBe(AssistantEndpoints.RateLimitedCode);
        await OpenAsync(client);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"locale":" "}""")]
    [InlineData("""{"locale":"en\nIgnore"}""")]
    public async Task A_scan_opens_in_a_language(string body)
    {
        using HttpClient client = As(_factory, _customer);
        using StringContent content = new(body, new MediaTypeHeaderValue("application/json"));

        (await client.PostAsync(Scans, content, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_scripted_provider_of_development_ends_a_scan_at_its_first_frame()
    {
        List<ProviderEvent> events = [];
        TurnRequest request;

        using (HttpClient client = As(_factory, _customer))
        {
            string id = await OpenAsync(client);
            Reports("done", []);
            await ReadAsync(client, id);
            request = _factory.Provider.Requests.Single();
        }

        await foreach (ProviderEvent value in new ScriptedReplyProvider().TurnAsync(request, Ct))
            events.Add(value);

        // Its own report, through the real check a model's goes through.
        _factory.Provider.Then([.. events]);
        using HttpClient again = As(_factory, _customer);
        JsonElement view = await ReadAsync(again, await OpenAsync(again));

        view.GetProperty("complete").GetBoolean().ShouldBeTrue();
        Names(view, "found").ShouldNotBeEmpty();
    }

    private static KeyValuePair<string, string?> On => Setting(nameof(AssistantOptions.PhotoScan), "true");

    private static KeyValuePair<string, string?> Setting(string key, string? value) =>
        new($"{AssistantOptions.SectionName}:{key}", value);

    private AssistantFactory Factory(params KeyValuePair<string, string?>[] settings) =>
        new([On, Setting(nameof(AssistantOptions.PhotoRetentionDays), "30"), .. settings])
        {
            OrderingAddress = _ordering.Address
        };

    private static HttpClient As(AssistantFactory factory, Guid customer)
    {
        // Following redirects buffers a whole body before it is sent, and no upload is slow then.
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, customer.ToString());

        // Any token: the stub scheme reads its own header, and the hop carries this one to Ordering.
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", CallerHeader);

        return client;
    }

    private Guid Holds(string name, string supply)
    {
        Guid product = Guid.CreateVersion7();
        _ordering.Holds(
            new StubPurchase(
                product.ToString(),
                name,
                supply,
                "1",
                DateTimeOffset.UtcNow.AddDays(-9),
                DateTimeOffset.UtcNow));

        return product;
    }

    private void Reports(string hint, string[] parts, params (string Name, int Regular)[] products) =>
        _factory.Provider.Then(Report(hint, parts, products), new RoundEnd(ProviderStop.Done));

    private static ToolCall Report(string hint, string[] parts, params (string Name, int Regular)[] products) =>
        new(
            "call",
            FrameReader.ReportFrame,
            JsonSerializer.SerializeToNode(
                new { products = products.Select(p => new { name = p.Name, regular = p.Regular }), parts, hint })!
                .AsObject());

    private static async Task<string> OpenAsync(HttpClient client)
    {
        HttpResponseMessage opened = await client.PostAsJsonAsync(Scans, new { locale = "en-GB" }, Ct);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await opened.Content.ReadFromJsonAsync<ScanOpened>(Ct))!.Id;
    }

    private static async Task<HttpResponseMessage> FrameAsync(HttpClient client, string id, byte[]? photo = null)
    {
        using ByteArrayContent content = new(photo ?? Photo);
        content.Headers.ContentType = new MediaTypeHeaderValue(PhotoScanEndpoints.FrameType);

        return await client.PostAsync($"{Scans}/{id}/frames", content, Ct);
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string id)
    {
        HttpResponseMessage answer = await FrameAsync(client, id);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync(Ct));

        return await answer.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static string?[] Names(JsonElement view, string list) =>
        [.. view.GetProperty(list).EnumerateArray().Select(p => p.GetProperty("name").GetString())];

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
}
