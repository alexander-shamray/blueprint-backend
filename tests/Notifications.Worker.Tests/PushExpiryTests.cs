using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Common.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Devices;
using Notifications.Application.Devices.RegisterDevice;
using Notifications.Application.Preferences;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Persistence;
using Notifications.Infrastructure.Push;
using Notifications.TestSupport;
using Shouldly;
using WireMock;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>ADR-417 on the push channel: a price proposal's delivery ends with the time to answer it.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PushExpiryTests(ServiceFixture fixture, PushSimulator simulator)
    : IClassFixture<PushSimulator>, IAsyncLifetime
{
    private NotificationsWorkerFactory _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetWithRelayAsync();
        simulator.Reset();
        _host = fixture.NewWorkerHost(settings: PushSettings.Both(simulator.BaseUrl));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_delivery_in_time_lives_at_the_provider_no_longer_than_the_time_to_answer()
    {
        await FannedOutAsync(DateTimeOffset.UtcNow.AddMinutes(30));

        (await PushPassAsync()).ShouldBe(new SendPass(1, 1));

        IRequestMessage sent = simulator.Server.LogEntries
            .Select(e => e.RequestMessage!)
            .Single(r => r.Path.EndsWith("/messages:send", StringComparison.Ordinal));
        string lifetime = JsonNode.Parse(sent.Body!)!["message"]!["android"]!["ttl"]!.GetValue<string>();
        int.Parse(lifetime.TrimEnd('s'), System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBeInRange(1, 30 * 60, "the give-up age is a day or so, and the proposal half an hour");
    }

    [Fact]
    public async Task A_delivery_that_waited_past_the_time_to_answer_ends_expired_and_calls_no_provider()
    {
        Notification notice = await FannedOutAsync(DateTimeOffset.UtcNow.AddMinutes(30));
        await fixture.ExecuteAsync(
            "UPDATE notifications.NotificationLog SET Parameters = {1} WHERE NotificationId = {0};",
            notice.NotificationId,
            Proposal(notice.OrderId, DateTimeOffset.UtcNow.AddSeconds(-1)));

        (await PushPassAsync()).ShouldBe(new SendPass(1, 1));

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        PushDelivery ended = await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().PushDeliveries
            .AsNoTracking()
            .SingleAsync(d => d.NotificationId == notice.NotificationId, Ct);
        ended.Status.ShouldBe(NotificationStatus.Undeliverable);
        ended.Reason.ShouldBe(NotificationReasons.Expired);
        ended.SendStartedAt.ShouldBeNull();
        simulator.Server.LogEntries.ShouldBeEmpty();
    }

    private static string Proposal(Guid order, DateTimeOffset answerBy) =>
        ParametersFormat.Write(
            new NotificationParameters { OrderId = order, OccurredAt = answerBy.AddHours(-1), AnswerBy = answerBy });

    /// <summary>A proposal's push, handed to its one device's delivery and due.</summary>
    private async Task<Notification> FannedOutAsync(DateTimeOffset answerBy)
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        Guid phone = Guid.CreateVersion7();
        await fixture.OrderAsync(order, customer);
        await fixture.StageContactAsync(customer, "aigerim@example.test", "en", TimeSpan.Zero);

        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            Result<DeviceWrite> written = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
                new RegisterDeviceCommand(
                    customer,
                    phone,
                    FcmPushProvider.Name,
                    PushSettings.FcmApp,
                    "device-phone",
                    1,
                    SHA256.HashData(phone.ToByteArray())),
                Ct);
            written.Value.Outcome.ShouldBe(DeviceWriteOutcome.Applied);
        }

        Notification notice = await fixture.PendingAsync(
            TemplateKeys.OrderPriceProposed,
            order,
            Proposal(order, answerBy),
            ConsentVocabulary.Push);
        (await _host.Services.GetRequiredService<SendWorker>().RunOnceAsync(Ct)).ShouldBe(new SendPass(1, 1));

        await ServiceFixture.WaitUntilAsync(async () =>
            await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM notifications.PushDeliveries
                WHERE Status = 'Pending'
                    AND NextAttemptAt > SYSDATETIMEOFFSET()
                """) == 0);

        return notice;
    }

    private Task<SendPass> PushPassAsync() => _host.Services.GetRequiredService<PushSendWorker>().RunOnceAsync(Ct);
}
