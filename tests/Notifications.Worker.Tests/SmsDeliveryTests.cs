using System.Text.Json.Nodes;
using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Contacts;
using Notifications.Application.Preferences;
using Notifications.Application.Preferences.SetPreference;
using Notifications.Application.Privacy.ErasePersonalData;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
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

/// <summary>ADR-270 against SQL Server and the simulator: an SMS notice from its claim to its end.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SmsDeliveryTests(ServiceFixture fixture, SmsSimulator simulator)
    : IClassFixture<SmsSimulator>, IAsyncLifetime
{
    private const string Mailbox = "aigerim@example.test";

    private NotificationsWorkerFactory _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetWithRelayAsync();
        simulator.Reset();
        _host = fixture.NewWorkerHost(settings: SmsSettings.At(simulator.BaseUrl));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_notice_is_texted_to_the_number_keycloak_holds_in_the_customer_s_language()
    {
        (Guid customer, Notification notice) = await OwedAsync();
        fixture.ContactAnswers(customer, Mailbox, "kk", number: SmsSettings.Number);

        (await PassAsync()).ShouldBe(new SendPass(1, 1));

        Notification sent = await fixture.NotificationAsync(notice.NotificationId);
        sent.Status.ShouldBe(NotificationStatus.Accepted, "its status is read before it ends (ADR-294)");
        sent.CompletedAt.ShouldBeNull();
        sent.NextAttemptAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow, "the first read waits a poll interval");
        sent.SendStartedAt.ShouldNotBeNull("the intent precedes the call");
        sent.TemplateVersion.ShouldBe(1);
        sent.Languages.ShouldBe("kk");

        ILogEntry call = simulator.Server.LogEntries.ShouldHaveSingleItem();
        call.RequestMessage!.Path.ShouldBe($"/v1/messages/{notice.NotificationId:D}");
        JsonNode body = JsonNode.Parse(call.RequestMessage.Body!)!;
        body["to"]!.GetValue<string>().ShouldBe(SmsSettings.Number);
        body["text"]!.GetValue<string>().ShouldContain(notice.OrderId.ToString("D"));
        body["expiresAt"]!.GetValue<DateTimeOffset>().ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        (await fixture.ContactAsync(customer)).ShouldNotBeNull().Number.ShouldBe(SmsSettings.Number);
        (await fixture.Relay.MessagesAsync(Ct)).ShouldBeEmpty("an SMS notice is never a mail");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("8 701 000 00 00")]
    public async Task A_customer_with_no_usable_number_ends_the_sms_notice_and_still_has_their_mail(string? number)
    {
        (Guid customer, Notification text) = await OwedAsync();
        Notification mail = await fixture.PendingAsync(TemplateKeys.OrderPlaced, text.OrderId);
        fixture.ContactAnswers(customer, Mailbox, "en", number: number);

        (await PassAsync()).ShouldBe(new SendPass(2, 2));

        Notification ended = await fixture.NotificationAsync(text.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.NoNumber);
        ended.SendStartedAt.ShouldBeNull("nothing was asked of a provider");
        simulator.Server.LogEntries.ShouldBeEmpty();
        (await fixture.NotificationAsync(mail.NotificationId)).Status.ShouldBe(NotificationStatus.Sent);
        fixture.ContactCalls(customer).ShouldBe(1, "one read serves both notices");
    }

    [Fact]
    public async Task A_customer_found_by_a_proved_number_alone_is_texted_and_their_mail_ends_with_no_mailbox()
    {
        (Guid customer, Notification text) = await OwedAsync();
        Notification mail = await fixture.PendingAsync(TemplateKeys.OrderPlaced, text.OrderId);
        fixture.ContactAnswers(customer, email: null, "en", number: SmsSettings.Number);

        (await PassAsync()).ShouldBe(new SendPass(2, 2));

        (await fixture.NotificationAsync(text.NotificationId)).Status.ShouldBe(NotificationStatus.Accepted);
        Notification ended = await fixture.NotificationAsync(mail.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.NoMailbox);
        ended.SendStartedAt.ShouldBeNull("nothing was asked of the relay");
        (await fixture.Relay.MessagesAsync(Ct)).ShouldBeEmpty();
        (await fixture.ContactAsync(customer)).ShouldNotBeNull().Email.ShouldBeNull();
    }

    [Fact]
    public async Task A_price_proposal_s_text_is_dropped_by_the_provider_at_the_time_its_answer_is_due()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        DateTimeOffset due = DateTimeOffset.UtcNow.AddMinutes(30);
        await fixture.OrderAsync(order, customer);
        fixture.ContactAnswers(customer, Mailbox, "en", number: SmsSettings.Number);
        await fixture.PendingAsync(
            TemplateKeys.OrderPriceProposed,
            order,
            Proposal(order, due),
            ConsentVocabulary.Sms);

        (await PassAsync()).ShouldBe(new SendPass(1, 1));

        string body = simulator.Server.LogEntries.ShouldHaveSingleItem().RequestMessage!.Body!;
        JsonNode.Parse(body)!["expiresAt"]!.GetValue<DateTimeOffset>().ShouldBe(due);
    }

    [Fact]
    public async Task A_refused_number_ends_the_notice()
    {
        (_, Notification notice) = await OwedAsync(SmsSettings.RefusedNumber);

        (await PassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.RecipientRefused);
    }

    [Fact]
    public async Task An_unavailable_provider_backs_the_notice_off_and_its_resend_is_the_same_message_and_no_mail()
    {
        (Guid customer, Notification notice) = await OwedAsync(SmsSettings.UnavailableNumber);
        using OutboundCount resent = ResentCounter.Resent(_host.Services);

        (await PassAsync()).ShouldBe(new SendPass(1, 0));

        Notification waiting = await fixture.NotificationAsync(notice.NotificationId);
        waiting.Status.ShouldBe(NotificationStatus.Pending);
        waiting.Attempts.ShouldBe(1);
        waiting.SendStartedAt.ShouldNotBeNull();

        await fixture.StageContactAsync(customer, Mailbox, "ru", TimeSpan.Zero, SmsSettings.Number);
        await fixture.ClearBackoffAsync(notice.NotificationId);
        (await PassAsync()).ShouldBe(new SendPass(1, 1));

        ILogEntry[] calls = [.. simulator.Server.LogEntries];
        calls.Select(c => c.RequestMessage!.Path).Distinct().ShouldHaveSingleItem(
            "the notice's id is the message's, which is what makes a repeat harmless");
        calls.Select(c => JsonNode.Parse(c.RequestMessage!.Body!)!["text"]!.GetValue<string>()).Distinct()
            .ShouldHaveSingleItem("a resend is the stamped text");
        resent.Value.ShouldBe(0, "the counter is of possible duplicate mails");
    }

    [Fact]
    public async Task A_withdrawn_sms_pair_suppresses_the_text_alone_and_reads_no_contact()
    {
        (Guid customer, Notification notice) = await OwedAsync();
        Guid withdrawal = await WithdrawAsync(customer, ConsentVocabulary.Sms);

        (await PassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Suppressed);
        ended.ConsentEntryId.ShouldBe(withdrawal);
        fixture.ContactCalls(customer).ShouldBe(0);
        simulator.Server.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_withdrawn_mail_pair_leaves_the_text_to_be_sent()
    {
        (Guid customer, Notification notice) = await OwedAsync(SmsSettings.Number);
        await WithdrawAsync(customer, ConsentVocabulary.Email);

        await PassAsync();

        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Accepted);
    }

    [Fact]
    public async Task A_fresh_contact_from_before_numbers_were_read_is_asked_for_again()
    {
        (Guid customer, Notification notice) = await OwedAsync();
        await fixture.StageContactAsync(customer, Mailbox, "en", TimeSpan.Zero);
        fixture.ContactAnswers(customer, Mailbox, "en", number: SmsSettings.Number);

        await PassAsync();

        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Accepted);
        fixture.ContactCalls(customer).ShouldBe(1);
    }

    [Fact]
    public async Task A_stored_contact_that_never_asked_for_a_number_waits_for_the_owner_and_its_mail_does_not()
    {
        (Guid customer, Notification text) = await OwedAsync();
        Notification mail = await fixture.PendingAsync(TemplateKeys.OrderPlaced, text.OrderId);
        await fixture.StageContactAsync(customer, Mailbox, "en", TimeSpan.Zero);
        fixture.ContactAnswers(customer, 503);

        (await PassAsync()).ShouldBe(new SendPass(2, 1));

        Notification waiting = await fixture.NotificationAsync(text.NotificationId);
        waiting.Status.ShouldBe(
            NotificationStatus.Pending,
            "an owner that cannot answer has not said there is no number");
        waiting.Attempts.ShouldBe(1);
        (await fixture.NotificationAsync(mail.NotificationId)).Status.ShouldBe(NotificationStatus.Sent);
    }

    [Fact]
    public async Task An_open_breaker_parks_the_texts_and_leaves_the_mail_to_go()
    {
        (Guid customer, Notification text) = await OwedAsync(SmsSettings.Number);
        Notification mail = await fixture.PendingAsync(TemplateKeys.OrderPlaced, text.OrderId);
        await OpenBreakerAsync();

        (await PassAsync()).ShouldBe(new SendPass(1, 1), "only the mail notice is claimed");

        Notification parked = await fixture.NotificationAsync(text.NotificationId);
        parked.Status.ShouldBe(NotificationStatus.Pending);
        parked.Attempts.ShouldBe(0, "a parked row is never claimed, so it keeps its backoff");
        (await fixture.NotificationAsync(mail.NotificationId)).Status.ShouldBe(NotificationStatus.Sent);
    }

    [Fact]
    public async Task A_notice_claimed_by_a_host_with_no_provider_waits_and_is_never_mailed()
    {
        (Guid customer, Notification notice) = await OwedAsync(SmsSettings.Number);

        (await fixture.RunSendPassAsync()).ShouldBe(new SendPass(1, 0));

        Notification waiting = await fixture.NotificationAsync(notice.NotificationId);
        waiting.Status.ShouldBe(NotificationStatus.Pending);
        waiting.Attempts.ShouldBe(1);
        (await fixture.Relay.MessagesAsync(Ct)).ShouldBeEmpty();

        await fixture.AgeAsync(notice.NotificationId, TimeSpan.FromDays(30));
        await fixture.ClearBackoffAsync(notice.NotificationId);
        await fixture.RunSendPassAsync();
        (await fixture.NotificationAsync(notice.NotificationId)).Reason.ShouldBe(NotificationReasons.GaveUp);
    }

    [Fact]
    public async Task An_erasure_deletes_the_number_and_the_pending_text_and_anonymises_the_sent_one()
    {
        (Guid customer, Notification sent) = await OwedAsync(SmsSettings.Number);
        await PassAsync();
        Notification pending =
            await fixture.PendingAsync(TemplateKeys.OrderConfirmed, sent.OrderId, channel: ConsentVocabulary.Sms);

        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
                new ErasePersonalDataCommand(Guid.CreateVersion7(), customer),
                Ct);
        }

        (await fixture.ContactAsync(customer)).ShouldBeNull("the number lives in the contact row and nowhere else");
        Notification evidence = (await fixture.NotificationsAsync(sent.OrderId)).ShouldHaveSingleItem();
        evidence.NotificationId.ShouldNotBe(pending.NotificationId);
        evidence.CustomerId.ShouldBeNull();
        evidence.Channel.ShouldBe(ConsentVocabulary.Sms, "the evidence of a send stays");
    }

    [Fact]
    public async Task No_line_the_host_logs_holds_the_number()
    {
        (_, Notification notice) = await OwedAsync(SmsSettings.UnavailableNumber);

        await PassAsync();

        string[] captured = [.. _host.CapturedLogs.Everything];
        captured.ShouldContain(
            line => line.Contains(notice.NotificationId.ToString(), StringComparison.Ordinal),
            "a capture that missed the fault would prove nothing");
        captured.ShouldNotContain(
            line => line.Contains(SmsSettings.Digits(SmsSettings.UnavailableNumber), StringComparison.Ordinal),
            "§13.4");
    }

    [Fact]
    public async Task An_accepted_text_is_read_once_due_and_ends_delivered_on_the_simulator_s_status()
    {
        (_, Notification notice) = await OwedAsync(SmsSettings.Number);
        await PassAsync();

        (await ReadPassAsync()).ShouldBe(new SendPass(0, 0), "the first read waits a poll interval");

        await fixture.ClearBackoffAsync(notice.NotificationId);
        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification delivered = await fixture.NotificationAsync(notice.NotificationId);
        delivered.Status.ShouldBe(NotificationStatus.Delivered);
        delivered.Reason.ShouldBeNull();
        delivered.CompletedAt.ShouldNotBeNull();
        ILogEntry read =
            simulator.Server.LogEntries.Where(e => e.RequestMessage!.Method == "GET").ShouldHaveSingleItem();
        read.RequestMessage!.Path.ShouldBe($"/v1/messages/{notice.NotificationId:D}");
    }

    [Fact]
    public async Task A_failed_status_ends_the_text_undeliverable()
    {
        (_, Notification notice) = await AcceptedAsync();
        AnswerRead(notice.NotificationId, 200, """{"status":"failed"}""");

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification ended = await fixture.NotificationAsync(notice.NotificationId);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.NotDelivered);
    }

    [Theory]
    [InlineData(200, """{"status":"accepted"}""")]
    [InlineData(404, "{}")]
    public async Task A_status_with_no_final_word_reads_the_text_again_a_poll_interval_on(int status, string body)
    {
        (_, Notification notice) = await AcceptedAsync();
        AnswerRead(notice.NotificationId, status, body);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 0));

        Notification waiting = await fixture.NotificationAsync(notice.NotificationId);
        waiting.Status.ShouldBe(NotificationStatus.Accepted);
        waiting.Attempts.ShouldBe(0, "an answer is no fault, so nothing backs off");
        waiting.NextAttemptAt.ShouldBeGreaterThanOrEqualTo(before + SmsReceiptWorker.PollInterval);
        (await ReadPassAsync()).ShouldBe(new SendPass(0, 0));
    }

    [Fact]
    public async Task A_provider_that_cannot_answer_backs_the_read_off()
    {
        (_, Notification notice) = await AcceptedAsync();
        AnswerRead(notice.NotificationId, 503, "{}");

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 0));

        Notification waiting = await fixture.NotificationAsync(notice.NotificationId);
        waiting.Status.ShouldBe(NotificationStatus.Accepted);
        waiting.Attempts.ShouldBe(1);
    }

    [Fact]
    public async Task A_text_read_past_its_horizon_ends_sent_and_the_provider_is_not_asked()
    {
        (_, Notification notice) = await AcceptedAsync();
        await fixture.AgeAsync(notice.NotificationId, TimeSpan.FromDays(30));

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));

        Notification unconfirmed = await fixture.NotificationAsync(notice.NotificationId);
        unconfirmed.Status.ShouldBe(NotificationStatus.Sent, "sent, and nothing known of the handset");
        unconfirmed.Reason.ShouldBeNull();
        simulator.Server.LogEntries.ShouldNotContain(e => e.RequestMessage!.Method == "GET");
    }

    [Fact]
    public async Task A_price_proposal_s_text_is_read_until_an_hour_past_the_time_its_answer_was_due()
    {
        Notification notice = await AcceptedProposalAsync();
        AnswerRead(notice.NotificationId, 200, """{"status":"accepted"}""");
        await AnswerDueAsync(
            notice,
            DateTimeOffset.UtcNow - SmsReceiptWorker.ReadAfterExpiry + TimeSpan.FromMinutes(5));

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 0), "the provider may still end it");

        await AnswerDueAsync(notice, DateTimeOffset.UtcNow - SmsReceiptWorker.ReadAfterExpiry);
        await fixture.ClearBackoffAsync(notice.NotificationId);

        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));
        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Sent);
        simulator.Server.LogEntries.Count(e => e.RequestMessage!.Method == "GET").ShouldBe(1, "not asked past it");
    }

    [Fact]
    public async Task An_erased_price_proposal_s_text_ends_sent_and_the_provider_is_not_asked()
    {
        Notification notice = await AcceptedProposalAsync();

        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
                new ErasePersonalDataCommand(Guid.CreateVersion7(), notice.CustomerId!.Value),
                Ct);
        }

        (await fixture.NotificationAsync(notice.NotificationId)).Parameters.ShouldBeEmpty();
        (await ReadPassAsync()).ShouldBe(new SendPass(1, 1));
        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Sent);
        simulator.Server.LogEntries.ShouldNotContain(e => e.RequestMessage!.Method == "GET");
    }

    [Fact]
    public async Task An_open_breaker_reads_nothing()
    {
        (_, Notification notice) = await AcceptedAsync();
        await OpenBreakerAsync();

        (await ReadPassAsync()).ShouldBe(new SendPass(0, 0));

        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Accepted);
    }

    [Fact]
    public async Task An_accepted_text_claimed_by_a_host_with_no_provider_waits_and_still_ends_at_its_horizon()
    {
        (_, Notification notice) = await AcceptedAsync();
        await using NotificationsWorkerFactory bare = fixture.NewWorkerHost();
        SmsReceiptWorker reads = bare.Services.GetRequiredService<SmsReceiptWorker>();

        (await reads.RunOnceAsync(Ct)).ShouldBe(new SendPass(1, 0));
        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Accepted);

        await fixture.AgeAsync(notice.NotificationId, TimeSpan.FromDays(30));
        await fixture.ClearBackoffAsync(notice.NotificationId);
        (await reads.RunOnceAsync(Ct)).ShouldBe(new SendPass(1, 1));
        (await fixture.NotificationAsync(notice.NotificationId)).Status.ShouldBe(NotificationStatus.Sent);
    }

    /// <summary>A text the provider took, its first read made due.</summary>
    private async Task<(Guid Customer, Notification Notice)> AcceptedAsync()
    {
        (Guid customer, Notification notice) = await OwedAsync(SmsSettings.Number);
        (await PassAsync()).ShouldBe(new SendPass(1, 1));
        await fixture.ClearBackoffAsync(notice.NotificationId);

        return (customer, notice);
    }

    /// <summary>A price proposal's text the provider took in time, its first read made due.</summary>
    private async Task<Notification> AcceptedProposalAsync()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await fixture.OrderAsync(order, customer);
        await fixture.StageContactAsync(customer, Mailbox, "en", TimeSpan.Zero, SmsSettings.Number);
        Notification notice = await fixture.PendingAsync(
            TemplateKeys.OrderPriceProposed,
            order,
            Proposal(order, DateTimeOffset.UtcNow.AddMinutes(30)),
            ConsentVocabulary.Sms);
        (await PassAsync()).ShouldBe(new SendPass(1, 1));
        await fixture.ClearBackoffAsync(notice.NotificationId);

        return await fixture.NotificationAsync(notice.NotificationId);
    }

    private Task AnswerDueAsync(Notification notice, DateTimeOffset due) =>
        fixture.ExecuteAsync(
            "UPDATE notifications.NotificationLog SET Parameters = {1} WHERE NotificationId = {0};",
            notice.NotificationId,
            Proposal(notice.OrderId, due));

    private static string Proposal(Guid order, DateTimeOffset due) =>
        ParametersFormat.Write(
            new NotificationParameters { OrderId = order, OccurredAt = due.AddHours(-1), AnswerBy = due });

    private Task<SendPass> ReadPassAsync() => _host.Services.GetRequiredService<SmsReceiptWorker>().RunOnceAsync(Ct);

    private void AnswerRead(Guid notice, int status, string body) =>
        simulator.Server
            .Given(Request.Create().WithPath($"/v1/messages/{notice:D}").UsingGet())
            .AtPriority(0)
            .RespondWith(Response
                .Create()
                .WithStatusCode(status)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));

    /// <summary>An SMS notice owed to a customer, with a fresh contact when a number is given.</summary>
    private async Task<(Guid Customer, Notification Notice)> OwedAsync(string? number = null)
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await fixture.OrderAsync(order, customer);

        if (number is not null)
            await fixture.StageContactAsync(customer, Mailbox, "en", TimeSpan.Zero, number);

        return (
            customer,
            await fixture.PendingAsync(TemplateKeys.OrderPlaced, order, channel: ConsentVocabulary.Sms));
    }

    private Task<SendPass> PassAsync() => _host.Services.GetRequiredService<SendWorker>().RunOnceAsync(Ct);

    private async Task<Guid> WithdrawAsync(Guid customer, string channel)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();

        Result<PreferenceWrite> written = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new SetPreferenceCommand(customer, TemplateKeys.OrderPlaced, channel, false, null, "app"),
            Ct);

        return written.Value.State.Version!.Value;
    }

    private async Task OpenBreakerAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        ISmsChannel channel = scope.ServiceProvider.GetRequiredService<ISmsChannel>();

        // Each send is two faulted attempts, so half the minimum throughput fills a window.
        for (int i = 0; i < SmsHop.CircuitBreakerMinimumThroughput / 2; i++)
        {
            await Should.ThrowAsync<SmsUnavailableException>(() =>
                channel.SendAsync(SmsSettings.To(SmsSettings.UnavailableNumber), Ct));
        }

        _host.Services.GetRequiredService<SmsBreaker>().Park.IsOpen.ShouldBeTrue();
    }
}
