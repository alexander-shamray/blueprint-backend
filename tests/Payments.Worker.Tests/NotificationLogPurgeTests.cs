using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Payments.Infrastructure.Retention;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Worker.Tests;

/// <summary>ADR-250: the notification log is purged by age, by the worker, in bounded passes.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class NotificationLogPurgeTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Window = TimeSpan.FromDays(90);

    /// <summary>The worker on the fixture's database and a clock the test holds still.</summary>
    private sealed class Factory(string connectionString, string? retention = null)
        : PaymentsWorkerFactory(connectionString)
    {
        protected override IReadOnlyDictionary<string, string> Settings =>
            retention is null
                ? base.Settings
                : new Dictionary<string, string> { [$"{NotificationLogOptions.SectionName}:Retention"] = retention };

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
            });
        }
    }

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void The_log_is_kept_ninety_days_unless_a_deployment_says_otherwise()
    {
        new NotificationLogOptions().Retention.ShouldBe(Window);
    }

    [Fact]
    public async Task A_row_older_than_the_window_goes_and_one_at_its_edge_stays()
    {
        await StageAsync("evt_old", Now - Window - TimeSpan.FromSeconds(1));
        await StageAsync("evt_edge", Now - Window);
        await StageAsync("evt_new", Now - TimeSpan.FromDays(1));
        await using Factory worker = new(fixture.ConnectionString);

        int purged = await Purge(worker);

        purged.ShouldBe(1);
        (await HeldAsync()).ShouldBe(["evt_edge", "evt_new"]);
    }

    [Fact]
    public async Task A_deployments_window_is_the_one_applied()
    {
        await StageAsync("evt_two_days", Now - TimeSpan.FromDays(2));
        await using Factory worker = new(fixture.ConnectionString, retention: "1.00:00:00");

        (await Purge(worker)).ShouldBe(1);
    }

    [Fact]
    public async Task A_backlog_larger_than_a_pass_drains_over_two()
    {
        int cap = PaymentsRetentionService.BatchSize * PaymentsRetentionService.MaxBatchesPerPass;
        await StageManyAsync(cap + 3);
        await using Factory worker = new(fixture.ConnectionString);

        // A pass ends even on a backlog, so the loop's stop is never further away than one pass (§9.5's reason).
        (await Purge(worker)).ShouldBe(cap);
        (await Purge(worker)).ShouldBe(3);

        // What starts the second pass at once rather than an interval later (ADR-251).
        PaymentsRetentionService.EndedOnItsBound(cap).ShouldBeTrue();
        PaymentsRetentionService.EndedOnItsBound(3).ShouldBeFalse();
        (await HeldAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_host_is_ready_on_a_migrated_database()
    {
        await using Factory worker = new(fixture.ConnectionString);
        using HttpClient client = worker.CreateClient();

        HttpResponseMessage response =
            await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
    }

    [Fact]
    public async Task Two_replicas_purging_at_once_take_every_row_between_them_and_neither_faults()
    {
        await StageManyAsync(1200);
        await using Factory first = new(fixture.ConnectionString);
        await using Factory second = new(fixture.ConnectionString);

        int[] purged = await Task.WhenAll(Purge(first), Purge(second));

        // Whichever each took, the two took them all between them and neither faulted on the other's rows.
        purged.Sum().ShouldBe(1200);
        (await HeldAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("0.23:59:59")]
    [InlineData("00:00:00")]
    [InlineData("-1.00:00:00")]
    public async Task A_window_under_a_day_refuses_the_host(string retention)
    {
        await using Factory worker = new(fixture.ConnectionString, retention);

        // Read at start, as every host's options are (§15.4): a window this short would purge what a resend dedupes on.
        Should.Throw<OptionsValidationException>(() => worker.Services)
            .Message.ShouldContain(NotificationLogOptions.SectionName);
    }

    private static Task<int> Purge(Factory worker) =>
        worker.Services.GetRequiredService<PaymentsRetentionService>()
            .PurgeAsync(TestContext.Current.CancellationToken);

    private Task StageAsync(string eventId, DateTimeOffset receivedAt) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentNotifications
                (Channel, EventId, OrderId, Reference, Kind, Amount, Currency, OccurredAt, ReceivedAt, Outcome)
            VALUES ('default', {0}, NEWID(), 'psp_1', 'authorised', 10, 'EUR', {1}, {1}, 'applied');
            """,
            eventId,
            receivedAt);

    private Task StageManyAsync(int rows) =>
        fixture.ExecuteAsync(
            """
            WITH numbers AS (
                SELECT TOP ({0}) n = ROW_NUMBER() OVER (ORDER BY (SELECT NULL))
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT INTO payments.PaymentNotifications
                (Channel, EventId, OrderId, Reference, Kind, Amount, Currency, OccurredAt, ReceivedAt, Outcome)
            SELECT 'default', CONCAT('evt_', n), NEWID(), 'psp_1', 'authorised', 10, 'EUR', {1}, {1}, 'applied'
            FROM numbers;
            """,
            rows,
            Now - Window - TimeSpan.FromDays(1));

    private async Task<string[]> HeldAsync()
    {
        string joined = await fixture.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(CAST(EventId AS nvarchar(max)), ',') WITHIN GROUP (ORDER BY EventId), '') " +
            "AS Value " +
            "FROM payments.PaymentNotifications");

        return joined.Length == 0 ? [] : joined.Split(',');
    }
}
