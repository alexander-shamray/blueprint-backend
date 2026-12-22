using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Preferences;
using Notifications.Application.Preferences.SetPreference;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Notifications.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Notifications.Infrastructure.Messaging.DependencyInjection;

namespace Notifications.Worker.Tests;

/// <summary>ADR-364's reminder from the broker to the mailbox: only to a customer who asked for it.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RunningOutTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _reminder = Guid.CreateVersion7();

    private readonly Guid _customer = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetWithRelayAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_customer_who_never_asked_is_owed_nothing_and_no_record_names_them()
    {
        await DeliverAsync();

        (await fixture.NotificationsAsync(_reminder)).ShouldBeEmpty();
        (await fixture.OrderRecordAsync(_reminder)).ShouldBeNull();
    }

    [Fact]
    public async Task A_customer_who_asked_is_mailed_under_their_entry_and_told_how_to_stop_it()
    {
        fixture.ContactAnswers(_customer, "aigerim@example.test", "en");
        Guid optIn = await SetAsync(optedIn: true);
        await DeliverAsync();

        await fixture.SendUntilSettledAsync();

        Notification sent = (await fixture.NotificationsAsync(_reminder)).ShouldHaveSingleItem();
        sent.Status.ShouldBe(NotificationStatus.Sent);
        sent.ConsentEntryId.ShouldBe(optIn);
        MailpitSummary mail = (await fixture.Relay.WaitForAsync(1, Ct)).ShouldHaveSingleItem();
        string text = (await fixture.Relay.MessageAsync(mail.Id, Ct)).Text;
        text.ShouldContain("notification preferences");
        text.ShouldNotContain(_reminder.ToString("D"), Case.Insensitive, "the reminder's id says nothing to them");
    }

    [Fact]
    public async Task A_withdrawal_after_the_reminder_arrived_suppresses_it()
    {
        Guid optIn = await SetAsync(optedIn: true);
        await DeliverAsync();
        Guid withdrawal = await SetAsync(optedIn: false, optIn);

        await fixture.SendUntilSettledAsync();

        Notification ended = (await fixture.NotificationsAsync(_reminder)).ShouldHaveSingleItem();
        ended.Status.ShouldBe(NotificationStatus.Suppressed);
        ended.ConsentEntryId.ShouldBe(withdrawal);
        (await fixture.Relay.MessagesAsync(Ct)).ShouldBeEmpty();
    }

    private Task DeliverAsync() =>
        fixture.DeliverAsync(OrderEvents.RunningOut(_reminder, _customer, At), MessagingRegistration.RemindersQueue);

    private async Task<Guid> SetAsync(bool optedIn, Guid? readVersion = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result<PreferenceWrite> written = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new SetPreferenceCommand(
                _customer,
                TemplateKeys.RunningOut,
                ConsentVocabulary.Email,
                optedIn,
                readVersion,
                "commerce-app"),
            Ct);

        return written.Value.State.Version!.Value;
    }
}
