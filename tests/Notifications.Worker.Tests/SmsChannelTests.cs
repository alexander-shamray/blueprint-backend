using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Time.Testing;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Sms;
using Notifications.TestSupport;
using Shouldly;
using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>The adapter over a real HTTP server loading the simulator's own mappings (§12.7).</summary>
public sealed class SmsChannelTests : IClassFixture<SmsSimulator>, IDisposable
{
    private readonly SmsSimulator _simulator;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly CapturedLogs _logs = new();
    private readonly ServiceProvider _provider;
    private readonly ISmsChannel _channel;

    public SmsChannelTests(SmsSimulator simulator)
    {
        _simulator = simulator;
        _simulator.Reset();
        _provider = SmsSettings
            .Registered(Environments.Development, SmsSettings.At(simulator.BaseUrl), _clock, _logs)
            .PostConfigure<HttpStandardResilienceOptions>(SmsHop.ResilienceOptionsName, WaitForNoClock)
            .BuildServiceProvider();
        _channel = _provider.GetRequiredService<ISmsChannel>();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _provider.Dispose();

    [Fact]
    public async Task A_message_is_put_under_its_notice_s_id_with_the_key_the_number_the_text_and_its_expiry()
    {
        OutboundSms message = SmsSettings.To(SmsSettings.Number);

        (await _channel.SendAsync(message, Ct)).ShouldBeOfType<SmsResult.Accepted>();

        ILogEntry call = _simulator.Server.LogEntries.ShouldHaveSingleItem();
        call.RequestMessage!.Method.ShouldBe("PUT");
        call.RequestMessage.Path.ShouldBe($"/v1/messages/{message.NotificationId:D}");
        call.RequestMessage.Headers!["Authorization"].ShouldHaveSingleItem().ShouldBe($"Bearer {SmsSettings.Key}");

        JsonObject body = JsonNode.Parse(call.RequestMessage.Body!)!.AsObject();
        body.Select(member => member.Key).ShouldBe(["to", "text", "expiresAt"], ignoreOrder: true);
        body["to"]!.GetValue<string>().ShouldBe(SmsSettings.Number);
        body["text"]!.GetValue<string>().ShouldBe(message.Text);
        body["expiresAt"]!.GetValue<DateTimeOffset>().ShouldBe(message.GiveUpAt);
    }

    [Fact]
    public async Task A_refusal_is_an_answer_and_is_asked_once()
    {
        (await _channel.SendAsync(SmsSettings.To(SmsSettings.RefusedNumber), Ct)).ShouldBeOfType<SmsResult.Refused>();

        _simulator.Server.LogEntries.Count.ShouldBe(1, "a refusal is the provider's last word, so nothing repeats it");
    }

    [Theory]
    [InlineData(401, "{}", SmsFault.Credential, "credential", 1)]
    [InlineData(403, "{}", SmsFault.Credential, "credential", 1)]
    [InlineData(404, "{}", SmsFault.Rejected, "rejected", 1)]
    [InlineData(302, "{}", SmsFault.Rejected, "rejected", 1)]
    [InlineData(200, """{"status":"accepted"}""", SmsFault.Rejected, "rejected", 1)]
    [InlineData(202, """{"status":"refused"}""", SmsFault.Rejected, "rejected", 1)]
    [InlineData(202, "<html>+99900000001</html>", SmsFault.Rejected, "rejected", 1)]
    [InlineData(422, """{"title":"+99900000001 is malformed"}""", SmsFault.Rejected, "rejected", 1)]
    [InlineData(408, "{}", SmsFault.Transient, "transient", 2)]
    [InlineData(429, "{}", SmsFault.Transient, "transient", 2)]
    [InlineData(500, "{}", SmsFault.Transient, "transient", 2)]
    [InlineData(503, "{}", SmsFault.Transient, "transient", 2)]
    public async Task An_answer_the_protocol_does_not_define_is_a_fault_by_cause_and_only_a_transient_one_is_retried(
        int status,
        string body,
        SmsFault cause,
        string counted,
        int requests)
    {
        Answer(status, body);
        using OutboundCount unavailable = OutboundCounter.SmsUnavailable(_provider);

        SmsUnavailableException thrown = await FaultAsync(SmsSettings.Number);

        thrown.Cause.ShouldBe(cause);
        thrown.ToString().ShouldNotContain("999", Case.Sensitive, "§13.4: no fault's text holds a number");
        _simulator.Server.LogEntries.Count.ShouldBe(requests);
        unavailable.Of(counted).ShouldBe(requests, "each attempt is counted once");
        unavailable.Value.ShouldBe(requests);
    }

    [Fact]
    public async Task An_oversize_answer_is_refused_unread_and_retried()
    {
        Answer(202, new string(' ', SmsHop.MaxAnswerBytes + 1));

        (await FaultAsync(SmsSettings.Number)).Cause.ShouldBe(SmsFault.Transient);

        _simulator.Server.LogEntries.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_provider_slower_than_an_attempt_is_a_transient_fault_counted_for_each_attempt()
    {
        // A process's first request takes seconds, so one goes ahead and both attempts then reach the simulator.
        await _channel.ReadAsync(Guid.CreateVersion7(), Ct);
        _simulator.Server.ResetLogEntries();
        using OutboundCount unavailable = OutboundCounter.SmsUnavailable(_provider);

        Task<SmsUnavailableException> faulting = FaultAsync(SmsSettings.SlowNumber);

        while (!faulting.IsCompleted)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
            _clock.Advance(TimeSpan.FromMilliseconds(100));
        }

        (await faulting).Cause.ShouldBe(SmsFault.Transient);

        unavailable.Of("transient").ShouldBe(SmsHop.MaxRetryAttempts + 1, "each attempt timed out once");
        unavailable.Value.ShouldBe(SmsHop.MaxRetryAttempts + 1);

        // WireMock logs a request when its delayed answer ends, which must land in this test and not the next.
        await HeldUntilLoggedAsync(SmsHop.MaxRetryAttempts + 1);
        _simulator.Server.LogEntries.Count.ShouldBe(SmsHop.MaxRetryAttempts + 1);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        _simulator.Server
            .Given(Request.Create().WithPath("/v1/messages/*").UsingPut())
            .AtPriority(0)
            .RespondWith(
                Response.Create().WithStatusCode(307).WithHeader("Location", _simulator.BaseUrl + "elsewhere"));

        (await FaultAsync(SmsSettings.Number)).Cause.ShouldBe(SmsFault.Rejected);

        _simulator.Server.LogEntries.ShouldNotContain(
            e => e.RequestMessage!.Path == "/elsewhere",
            "a followed redirect would carry the number wherever it pointed");
    }

    [Theory]
    [InlineData(503)]
    [InlineData(401)]
    public async Task A_provider_that_refuses_everything_opens_the_breaker_and_parks_until_the_break_ends(int status)
    {
        Answer(status, "{}");
        BreakerPark park = _provider.GetRequiredService<SmsBreaker>().Park;

        for (int i = 0; i < SmsHop.CircuitBreakerMinimumThroughput && !park.IsOpen; i++)
            await FaultAsync(SmsSettings.Number);

        park.IsOpen.ShouldBeTrue();
        park.ParkedUntil.ShouldNotBeNull();
        int asked = _simulator.Server.LogEntries.Count;
        (await FaultAsync(SmsSettings.Number)).Cause.ShouldBe(SmsFault.Transient);
        _simulator.Server.LogEntries.Count.ShouldBe(asked, "an open breaker calls nothing");

        _clock.Advance(SmsHop.CircuitBreakerBreakDuration + TimeSpan.FromSeconds(1));
        park.IsOpen.ShouldBeFalse("past the break a pass claims, and its first send is the probe");
    }

    [Fact]
    public async Task A_refused_number_never_opens_the_breaker()
    {
        for (int i = 0; i < SmsHop.CircuitBreakerMinimumThroughput * 2; i++)
            await _channel.SendAsync(SmsSettings.To(SmsSettings.RefusedNumber), Ct);

        _provider.GetRequiredService<SmsBreaker>().Park.IsOpen.ShouldBeFalse("a customer's number is not an outage");
    }

    [Fact]
    public async Task No_log_line_holds_the_number_the_text_or_the_key()
    {
        await _channel.SendAsync(SmsSettings.To(SmsSettings.Number), Ct);
        await FaultAsync(SmsSettings.UnavailableNumber);

        string[] captured = [.. _logs.Everything];

        captured.ShouldNotBeEmpty("a capture that saw nothing would prove nothing");
        captured.ShouldNotContain(
            line => line.Contains(SmsSettings.Digits(SmsSettings.Number), StringComparison.Ordinal));
        captured.ShouldNotContain(
            line => line.Contains(SmsSettings.Digits(SmsSettings.UnavailableNumber), StringComparison.Ordinal));
        captured.ShouldNotContain(line => line.Contains("Order 42", StringComparison.Ordinal));
        captured.ShouldNotContain(line => line.Contains(SmsSettings.Key, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_status_is_read_under_the_notice_s_id_with_the_key_and_no_body()
    {
        Guid notice = Guid.CreateVersion7();

        (await _channel.ReadAsync(notice, Ct)).ShouldBe(SmsStatus.Delivered, "the simulator's every read");

        ILogEntry call = _simulator.Server.LogEntries.ShouldHaveSingleItem();
        call.RequestMessage!.Method.ShouldBe("GET");
        call.RequestMessage.Path.ShouldBe($"/v1/messages/{notice:D}");
        call.RequestMessage.Headers!["Authorization"].ShouldHaveSingleItem().ShouldBe($"Bearer {SmsSettings.Key}");
        call.RequestMessage.Body.ShouldBeNullOrEmpty();
    }

    [Theory]
    [InlineData(200, """{"status":"delivered"}""", SmsStatus.Delivered)]
    [InlineData(200, """{"status":"failed"}""", SmsStatus.Failed)]
    [InlineData(200, """{"status":"accepted"}""", SmsStatus.Awaited)]
    [InlineData(200, """{"status":"queued_at_carrier"}""", SmsStatus.Awaited)]
    [InlineData(404, "{}", SmsStatus.Awaited)]
    [InlineData(404, "", SmsStatus.Awaited)]
    [InlineData(405, "", SmsStatus.Awaited)]
    public async Task A_read_s_answer_is_a_status_and_an_unknown_word_or_none_held_awaits_the_next(
        int status,
        string body,
        SmsStatus read)
    {
        AnswerRead(status, body);

        (await _channel.ReadAsync(Guid.CreateVersion7(), Ct)).ShouldBe(read);

        _simulator.Server.LogEntries.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(401, "{}", SmsFault.Credential, 1)]
    [InlineData(403, "{}", SmsFault.Credential, 1)]
    [InlineData(202, """{"status":"delivered"}""", SmsFault.Rejected, 1)]
    [InlineData(200, "{}", SmsFault.Rejected, 1)]
    [InlineData(200, """{"status":""}""", SmsFault.Rejected, 1)]
    [InlineData(200, "<html>+99900000001</html>", SmsFault.Rejected, 1)]
    [InlineData(429, "{}", SmsFault.Transient, 2)]
    [InlineData(503, "{}", SmsFault.Transient, 2)]
    public async Task A_read_answer_the_protocol_does_not_define_is_a_fault_and_never_a_status(
        int status,
        string body,
        SmsFault cause,
        int requests)
    {
        AnswerRead(status, body);

        SmsUnavailableException thrown = await ReadFaultAsync();

        thrown.Cause.ShouldBe(cause);
        thrown.ToString().ShouldNotContain("999", Case.Sensitive, "§13.4: no fault's text holds a number");
        _simulator.Server.LogEntries.Count.ShouldBe(requests);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    public async Task Reads_a_provider_holds_no_status_for_never_open_the_breaker(int status)
    {
        AnswerRead(status, "{}");

        for (int i = 0; i < SmsHop.CircuitBreakerMinimumThroughput * 2; i++)
            await _channel.ReadAsync(Guid.CreateVersion7(), Ct);

        _provider.GetRequiredService<SmsBreaker>().Park.IsOpen.ShouldBeFalse(
            "a provider that serves no read is no outage (ADR-294)");
    }

    /// <summary>Retries at once and lifts the hop's total, so no case moves the clock to reach its retry.</summary>
    /// <remarks>A clock moved for the retry spends §9.7's attempt timeout on a process's slow first request.</remarks>
    private static void WaitForNoClock(HttpStandardResilienceOptions options)
    {
        options.Retry.DelayGenerator = _ => ValueTask.FromResult<TimeSpan?>(TimeSpan.Zero);
        options.TotalRequestTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
    }

    private Task<SmsUnavailableException> FaultAsync(string number) =>
        Should.ThrowAsync<SmsUnavailableException>(() => _channel.SendAsync(SmsSettings.To(number), Ct));

    private async Task HeldUntilLoggedAsync(int requests)
    {
        DateTimeOffset until = DateTimeOffset.UtcNow.AddSeconds(30);

        while (_simulator.Server.LogEntries.Count < requests && DateTimeOffset.UtcNow < until)
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
    }

    private Task<SmsUnavailableException> ReadFaultAsync() =>
        Should.ThrowAsync<SmsUnavailableException>(() => _channel.ReadAsync(Guid.CreateVersion7(), Ct));

    private void AnswerRead(int status, string body) =>
        _simulator.Server
            .Given(Request.Create().WithPath("/v1/messages/*").UsingGet())
            .AtPriority(0)
            .RespondWith(Response
                .Create()
                .WithStatusCode(status)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));

    private void Answer(int status, string body) =>
        _simulator.Server
            .Given(Request.Create().WithPath("/v1/messages/*").UsingPut())
            .AtPriority(0)
            .RespondWith(Response
                .Create()
                .WithStatusCode(status)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));
}
