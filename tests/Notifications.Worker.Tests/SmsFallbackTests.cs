using System.Text.Json.Nodes;
using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Preferences;
using Notifications.Application.Preferences.SetPreference;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Sms;
using Notifications.TestSupport;
using Shouldly;
using WireMock;
using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Types;
using WireMock.Util;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>ADR-296 against SQL Server and two simulators: a text the first reports failed goes on.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SmsFallbackTests(ServiceFixture fixture, SmsSimulator first, SmsFallbackSimulator second)
    : IClassFixture<SmsSimulator>, IClassFixture<SmsFallbackSimulator>, IAsyncLifetime
{
    private NotificationsWorkerFactory _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetWithRelayAsync();
        first.Reset();
        second.Reset();
        _host = fixture.NewWorkerHost(settings: SmsSettings.At(first.BaseUrl, second.BaseUrl));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_text_the_first_reports_failed_goes_to_the_second_and_its_status_is_read_there()
    {
        Notification notice = await AcceptedAsync();
        AnswerRead(first.Server, notice.NotificationId, Failed);

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 0), "handed on, not ended");

        Notification handed = await fixture.NotificationAsync(notice.NotificationId);
        handed.Status.ShouldBe(NotificationStatus.Pending);
        handed.FellBack.ShouldBeTrue();
        handed.Reason.ShouldBeNull();
        second.Server.LogEntries.ShouldBeEmpty("the second is asked at the next send pass");

        await fixture.ClearBackoffAsync(notice.NotificationId);
        (await SendPassAsync()).ShouldBe(new SendPass(1, 1));
        await fixture.ClearBackoffAsync(notice.NotificationId);
        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification delivered = await fixture.NotificationAsync(notice.NotificationId);
        delivered.Status.ShouldBe(NotificationStatus.Delivered, "on the second's word");
        delivered.SendStartedAt.ShouldBe(handed.SendStartedAt, "one intent, stamped once");
        first.Server.LogEntries.Select(e => e.RequestMessage!.Method).ShouldBe(["PUT", "GET"]);
        second.Server.LogEntries.Select(e => e.RequestMessage!.Method).ShouldBe(["PUT", "GET"]);
        ILogEntry sent = second.Server.LogEntries[0];
        sent.RequestMessage!.Path.ShouldBe($"/v1/messages/{notice.NotificationId:D}");
        Text(sent).ShouldBe(Text(first.Server.LogEntries[0]), "a resend is the stamped text");
    }

    [Fact]
    public async Task A_text_the_first_refuses_ends_and_is_never_handed_on()
    {
        Notification notice = await OwedAsync(SmsSettings.RefusedNumber);

        (await SendPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.RecipientRefused);
        ended.FellBack.ShouldBeFalse("a refusal is the number's, an opt-out among them, and no route around it");
        second.Server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_second_s_failure_ends_the_text_as_one_provider_s_would()
    {
        Notification notice = await HandedOnAsync();
        await SendPassAsync();
        await fixture.ClearBackoffAsync(notice.NotificationId);
        AnswerRead(second.Server, notice.NotificationId, Failed);

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.NotDelivered);
        ended.FellBack.ShouldBeTrue();
    }

    [Fact]
    public async Task A_pair_withdrawn_since_the_intent_ends_a_failed_text_rather_than_handing_it_on()
    {
        Notification notice = await AcceptedAsync();
        await SetAsync((await fixture.NotificationAsync(notice.NotificationId)).CustomerId!.Value, optedIn: false);
        AnswerRead(first.Server, notice.NotificationId, Failed);

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.NotDelivered);
        ended.FellBack.ShouldBeFalse("a second processor is a new send, which the withdrawal reaches");
        second.Server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_pair_renewed_since_the_intent_ends_a_failed_text_so_both_sends_name_one_entry()
    {
        Notification notice = await AcceptedAsync();
        Notification sent = await fixture.NotificationAsync(notice.NotificationId);
        PreferenceWrite withdrawn = await SetAsync(sent.CustomerId!.Value, optedIn: false);
        (await SetAsync(sent.CustomerId!.Value, optedIn: true, withdrawn.State.Version)).State.OptedIn.ShouldBeTrue();
        AnswerRead(first.Server, notice.NotificationId, Failed);

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.FellBack.ShouldBeFalse("the second's send would rest on an entry the row cannot also name");
        ended.ConsentEntryId.ShouldBe(sent.ConsentEntryId, "the first send's evidence is kept");
        second.Server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_open_second_breaker_parks_only_the_texts_handed_to_it()
    {
        Notification handed = await HandedOnAsync();
        Notification owed = await OwedAsync(SmsSettings.Number);
        await OpenSecondBreakerAsync();

        (await SendPassAsync()).ShouldBe(new SendPass(1, 1), "only the first provider's text is claimed");

        Notification parked = await fixture.NotificationAsync(handed.NotificationId);
        parked.Status.ShouldBe(NotificationStatus.Pending);
        parked.Attempts.ShouldBe(0, "a parked row is never claimed");
        (await fixture.NotificationAsync(owed.NotificationId)).Status.ShouldBe(NotificationStatus.Accepted);
    }

    [Fact]
    public async Task A_text_handed_on_waits_on_a_host_that_names_no_second_and_never_goes_back_to_the_first()
    {
        Notification notice = await HandedOnAsync();
        await using NotificationsWorkerFactory one = fixture.NewWorkerHost(settings: SmsSettings.At(first.BaseUrl));

        (await one.Services.GetRequiredService<SendWorker>().RunOnceAsync(Ct)).ShouldBe(new SendPass(1, 0));

        Notification waiting = await fixture.NotificationAsync(notice.NotificationId);
        waiting.Status.ShouldBe(NotificationStatus.Pending);
        waiting.Attempts.ShouldBe(1, "it backs off until a second is named again, or it gives up");
        first.Server.LogEntries.Count(e => e.RequestMessage!.Method == "PUT").ShouldBe(1);
    }

    [Fact]
    public async Task A_notice_erased_while_the_provider_took_it_ends_its_pass_with_no_fault()
    {
        Notification notice = await OwedAsync(SmsSettings.Number);
        first.Server
            .Given(Request.Create().WithPath($"/v1/messages/{notice.NotificationId:D}").UsingPut())
            .AtPriority(0)
            .RespondWith(Response.Create().WithCallback(async _ =>
            {
                await fixture.ExecuteAsync(
                    "DELETE FROM notifications.NotificationLog WHERE NotificationId = {0}",
                    notice.NotificationId);

                return new ResponseMessage
                {
                    StatusCode = 202,
                    Headers = new Dictionary<string, WireMockList<string>> { ["Content-Type"] = "application/json" },
                    BodyData = new BodyData { DetectedBodyType = BodyType.String, BodyAsString = Accepted }
                };
            }));

        (await SendPassAsync()).ShouldBe(new SendPass(1, 0), "nothing is left to move");

        first.Server.LogEntries.ShouldHaveSingleItem("an answer the channel could not read would be asked for again");
        _host.CapturedLogs.Everything.ShouldNotContain(
            line => line.Contains("Exception", StringComparison.Ordinal),
            "an erasure under a send is no fault of the pass (§11.7)");
    }

    private const string Accepted = """{"status":"accepted"}""";

    private static string Text(ILogEntry call) =>
        JsonNode.Parse(call.RequestMessage!.Body!)!["text"]!.GetValue<string>();

    private const string Failed = """{"status":"failed"}""";

    private static void AnswerRead(WireMockServer server, Guid notice, string body) =>
        server
            .Given(Request.Create().WithPath($"/v1/messages/{notice:D}").UsingGet())
            .AtPriority(0)
            .RespondWith(Response
                .Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));

    private async Task<Notification> OwedAsync(string number)
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await fixture.OrderAsync(order, customer);
        await fixture.StageContactAsync(customer, "aigerim@example.test", "en", TimeSpan.Zero, number);

        return await fixture.PendingAsync(TemplateKeys.OrderPlaced, order, channel: ConsentVocabulary.Sms);
    }

    /// <summary>A text the first provider took, its first read made due.</summary>
    private async Task<Notification> AcceptedAsync()
    {
        Notification notice = await OwedAsync(SmsSettings.Number);
        (await SendPassAsync()).ShouldBe(new SendPass(1, 1));
        await fixture.ClearBackoffAsync(notice.NotificationId);

        return notice;
    }

    /// <summary>A text the first reported failed, handed on and due its send to the second.</summary>
    private async Task<Notification> HandedOnAsync()
    {
        Notification notice = await AcceptedAsync();
        AnswerRead(first.Server, notice.NotificationId, Failed);
        (await ReadPassAsync()).ShouldBe(new SendPass(1, 0));
        await fixture.ClearBackoffAsync(notice.NotificationId);

        return notice;
    }

    private async Task<PreferenceWrite> SetAsync(Guid customer, bool optedIn, Guid? readVersion = null)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();

        Result<PreferenceWrite> written = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new SetPreferenceCommand(
                customer,
                TemplateKeys.OrderPlaced,
                ConsentVocabulary.Sms,
                optedIn,
                readVersion,
                "app"),
            Ct);

        return written.Value;
    }

    private Task<SendPass> SendPassAsync() => _host.Services.GetRequiredService<SendWorker>().RunOnceAsync(Ct);

    private Task<SendPass> ReadPassAsync() => _host.Services.GetRequiredService<SmsReceiptWorker>().RunOnceAsync(Ct);

    private async Task OpenSecondBreakerAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        ISmsChannel channel = scope.ServiceProvider.GetRequiredKeyedService<ISmsChannel>(SmsHop.FallbackClientName);

        // Each send is two faulted attempts, so half the minimum throughput fills a window.
        for (int i = 0; i < SmsHop.CircuitBreakerMinimumThroughput / 2; i++)
        {
            await Should.ThrowAsync<SmsUnavailableException>(() =>
                channel.SendAsync(SmsSettings.To(SmsSettings.UnavailableNumber), Ct));
        }

        SmsBreaker breakers = _host.Services.GetRequiredService<SmsBreaker>();
        breakers.Fallback.IsOpen.ShouldBeTrue();
        breakers.Park.IsOpen.ShouldBeFalse("each provider has a breaker of its own");
    }
}
