using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using Common.Application;
using Common.Infrastructure.Tracing;
using Microsoft.Extensions.Options;
using Payments.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure.Persistence;
using Payments.Infrastructure.Reconciliation;
using Payments.TestSupport;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace Payments.Worker.Tests;

/// <summary>ADR-252: the worker asks a provider about each payment a check is owed for, under a lease.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ReconciliationTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Refunds = "payments.refunds.overdue";
    private const string Collections = "payments.collections.overdue";

    private static readonly DateTimeOffset Now = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Due = Now.AddMinutes(-10);

    /// <summary>Orders whose start key the simulator holds nothing under, and an authorised payment.</summary>
    private static readonly Guid Unheld = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c0001");

    private static readonly Guid Held = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c0a17");

    /// <summary>The worker on the fixture's database and provider, and a clock the test holds still.</summary>
    private sealed class Factory(
        string connectionString,
        string provider,
        string? key = null,
        string? value = null,
        bool mismatch = false)
        : PaymentsWorkerFactory(connectionString, provider)
    {
        protected override IReadOnlyDictionary<string, string> Settings =>
            key is null
                ? base.Settings
                : new Dictionary<string, string> { [$"{ReconciliationOptions.SectionName}:{key}"] = value! };

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new StillClock());

                if (mismatch)
                {
                    services.RemoveAll<IDispatcher>();
                    services.AddScoped<IDispatcher, MismatchingDispatcher>();
                }
            });
        }
    }

    /// <summary>What ADR-246's unit throws once money taken in one step is recorded as not returned.</summary>
    private sealed class MismatchingDispatcher : IDispatcher
    {
        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default) =>
            throw new PaymentMismatchException("Money taken in one step was not returned.");

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The loop asks no query.");
    }

    /// <summary>Holds the instant and leaves timers real: a held timer would never end a provider's retry.</summary>
    private sealed class StillClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private Factory Worker() => new(fixture.ConnectionString, fixture.Provider.Urls[0] + "/");

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Task<IReadOnlyList<string>> Pass(Factory worker) =>
        worker.Services.GetRequiredService<ReconciliationWorker>().RunOnceAsync(TestContext.Current.CancellationToken);

    [Fact]
    public void The_pace_is_the_documented_one_unless_a_deployment_says_otherwise()
    {
        ReconciliationOptions options = new();

        options.PendingAge.ShouldBe(TimeSpan.FromMinutes(2));
        options.Tick.ShouldBe(TimeSpan.FromSeconds(15));
        options.ClaimBatchSize.ShouldBe(10);
        options.LeaseSeconds.ShouldBe(1200);
        options.Fault().ShouldBeNull();
        options.Interval.ShouldBe(TimeSpan.FromMinutes(1));
        options.MaxInterval.ShouldBe(TimeSpan.FromMinutes(15));
        options.CancelledGrace.ShouldBe(TimeSpan.FromHours(24));
        options.RefundOverdueAge.ShouldBe(TimeSpan.FromDays(5));
        options.CollectionOverdueAge.ShouldBe(TimeSpan.FromDays(14));
    }

    [Fact]
    public async Task A_pending_payment_its_provider_authorised_is_settled_without_a_notification()
    {
        Guid order = await SeedAsync("Pending", "psp_1", Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        (await RowAsync(order)).ShouldBe("Authorised|none|unleased|1");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM payments.OutboxMessages WHERE MessageType LIKE '%PaymentAuthorised%'"))
            .ShouldBe(1, "the saga hears of the payment as it would have from the notification");
    }

    [Fact]
    public async Task A_pending_payment_its_provider_took_in_one_step_is_settled_as_captured()
    {
        Guid order = await SeedAsync("Pending", "psp_06_p", Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        (await RowAsync(order)).ShouldBe("Captured|none|unleased|1");
        (await StagedAsync(".PaymentAuthorised")).ShouldBe(1);
        (await StagedAsync(".PaymentCaptured")).ShouldBe(1);
    }

    [Fact]
    public async Task A_check_links_to_the_trace_that_opened_the_payment_and_carries_its_verdict_onward()
    {
        ConcurrentQueue<Activity> passes = [];
        using ActivityListener listener = Listen(passes);
        Guid order = await SeedAsync("Pending", "psp_1", Due);
        await fixture.ExecuteAsync("DELETE FROM payments.PaymentIntents WHERE OrderId = {0}", order);
        ActivityTraceId opening = await InTraceAsync(db =>
        {
            PaymentIntent opened = PaymentIntent.Open(
                PaymentIntentId.First(new OrderId(order)),
                42.10m,
                "EUR",
                "default",
                Due);
            opened.RequireAction("psp_1", new PaymentAction(PaymentAction.Display, "CODE", Now.AddMinutes(5)), Due);
            db.Add(opened);
            return Task.CompletedTask;
        });
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        // A trace of its own, so a payment asked about for days does not stretch the order's.
        Activity pass = passes.Single(p => Equals(p.GetTagItem("payments.order.id"), order));
        pass.TraceId.ShouldNotBe(opening);
        pass.Links.ShouldContain(link => link.Context.TraceId == opening);
        (await fixture.OutboxAsync())
            .Single(row => row.MessageType.EndsWith("PaymentAuthorised", StringComparison.Ordinal))
            .TraceParent.ShouldNotBeNull()
            .ShouldContain(pass.TraceId.ToHexString());
    }

    [Fact]
    public async Task A_check_a_refund_makes_owed_is_stamped_by_the_refund_and_an_ended_one_keeps_its_stamp()
    {
        using ActivityListener listener = Listen([]);
        Guid order = await SeedAsync("Captured", "psp_1", Due);
        await fixture.ExecuteAsync("UPDATE payments.PaymentIntents SET NextCheckAt = NULL");

        ActivityTraceId refunding = await InTraceAsync(async db =>
            (await FindAsync(db, order)).AwaitRefund(Now).ShouldBeTrue());
        await InTraceAsync(async db => (await FindAsync(db, order)).StopChecking().ShouldBeTrue());

        (await fixture.ScalarAsync<string>(
            "SELECT Value = TraceParent FROM payments.PaymentIntents WHERE OrderId = {0}",
            order)).ShouldContain(refunding.ToHexString());
    }

    [Fact]
    public async Task A_payment_written_with_no_trace_is_checked_with_no_link()
    {
        // As the version without the columns wrote it (§7.4).
        ConcurrentQueue<Activity> passes = [];
        using ActivityListener listener = Listen(passes);
        Guid order = await SeedAsync("Pending", "psp_1", Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        passes.Single(p => Equals(p.GetTagItem("payments.order.id"), order)).Links.ShouldBeEmpty();
    }

    private static async Task<PaymentIntent> FindAsync(PaymentsDbContext db, Guid order) =>
        (await db.PaymentIntents.FindAsync([new OrderId(order), 0], TestContext.Current.CancellationToken))
            .ShouldNotBeNull();

    /// <summary>One write of the host's context inside a request span, whose trace it returns.</summary>
    private async Task<ActivityTraceId> InTraceAsync(Func<PaymentsDbContext, Task> write)
    {
        using ActivitySource requests = new("Request");
        using Activity request = requests.StartActivity("request").ShouldNotBeNull();
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        await write(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return request.TraceId;
    }

    private static ActivityListener Listen(ConcurrentQueue<Activity> passes)
    {
        ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name is "Request" or StagedTrace.ClaimSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == StagedTrace.ClaimSourceName)
                    passes.Enqueue(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    [Fact]
    public async Task A_payment_younger_than_the_pending_age_is_left_to_its_notification()
    {
        await SeedAsync("Pending", "psp_1", Now.AddMinutes(-1));
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBeEmpty();

        fixture.Provider.LogEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_payment_still_pending_is_asked_again_an_interval_later()
    {
        Guid order = await SeedAsync("Pending", "psp_03_wait", Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Pending]);
        (await Pass(worker)).ShouldBeEmpty("the row is not due again until its interval has passed");

        (await RowAsync(order)).ShouldBe($"Pending|{Now.AddMinutes(1):O}|unleased|1");
    }

    [Fact]
    public async Task The_interval_doubles_with_each_check_up_to_its_ceiling()
    {
        Guid third = await SeedAsync("Pending", "psp_03_a", Due, attempts: 2);
        Guid twentieth = await SeedAsync("Pending", "psp_03_b", Due, attempts: 19);
        await using Factory worker = Worker();

        await Pass(worker);

        (await RowAsync(third)).ShouldBe($"Pending|{Now.AddMinutes(4):O}|unleased|3");
        (await RowAsync(twentieth)).ShouldBe($"Pending|{Now.AddMinutes(15):O}|unleased|20");
    }

    [Fact]
    public async Task A_provider_that_cannot_be_reached_backs_the_row_off_and_moves_nothing()
    {
        Guid order = await SeedAsync("Pending", "psp_1", Due);
        await using Factory worker = new(fixture.ConnectionString, "http://psp.invalid/");

        (await Pass(worker)).ShouldBe([ReconciliationWorker.Fault]);

        (await RowAsync(order)).ShouldBe($"Pending|{Now.AddMinutes(1):O}|unleased|1");
    }

    [Fact]
    public async Task A_cancelled_payment_its_provider_holds_authorised_is_flagged_voided_and_checked_no_more()
    {
        Guid order = await SeedAsync("Cancelled", "psp_1", Due, cancelled: true);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        (await LateAsync(order)).ShouldBe("reported|returned");

        // ADR-255: the cancellation spent the order's void key on this reference, so this void has its own.
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage?.Method == "POST")
            .Select(e => $"{e.RequestMessage!.AbsolutePath} {e.RequestMessage.Headers!["Idempotency-Key"][0]}")
            .ShouldBe([$"/v2/payments/psp_1/void void-late:{order}"]);
    }

    [Fact]
    public async Task A_cancelled_payment_its_provider_took_is_flagged_refunded_and_checked_no_more()
    {
        Guid order = await SeedAsync("Cancelled", "psp_06_a", Due, cancelled: true);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        (await LateAsync(order)).ShouldBe("reported|returned");
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage?.Method == "POST")
            .Select(e => e.RequestMessage!.AbsolutePath)
            .ShouldBe(["/v2/payments/psp_06_a/refunds"]);
    }

    [Fact]
    public async Task A_late_refund_its_provider_has_not_settled_is_asked_about_again_and_reported_once()
    {
        Guid order = await SeedAsync("Cancelled", "psp_06_08_a", Now.AddHours(-25), cancelled: true);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returning]);

        // Past its grace, and still checked: money found is asked about until it is back.
        (await RowAsync(order)).ShouldBe($"Cancelled|{Now.AddMinutes(1):O}|unleased|1");
        (await LateAsync(order)).ShouldBe("reported|owed");

        await DueAgainAsync(order);

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returning]);

        (await ReportsAsync()).ShouldBe(1, "the second check finds the same money and tells nobody again");
    }

    [Fact]
    public async Task A_late_refund_its_provider_refuses_is_counted_until_a_person_has_returned_the_money()
    {
        Guid order = await SeedAsync("Cancelled", "psp_06_09_a", Now.AddHours(-25), cancelled: true);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Unreturned]);

        // ADR-261: past its grace too, and at the ceiling at once, so PaymentNeedsAPerson holds on the next count.
        (await RowAsync(order)).ShouldBe($"Cancelled|{Now.AddMinutes(15):O}|unleased|1");
        (await LateAsync(order)).ShouldBe("reported|owed");

        await DueAgainAsync(order);
        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Unreturned]);

        fixture.Provider.LogEntries
            .Count(e => e.RequestMessage?.Method == "POST")
            .ShouldBe(1, "the refund its provider refused is never sent again");
        (await ReportsAsync()).ShouldBe(1);
        (await RefundFailuresAsync()).ShouldBe(1, "the second check tells nobody again");

        // The person returns it at the provider, under an id of the provider's own.
        Reads("psp_06_09_a", Guid.NewGuid(), "succeeded", minor: 4210);
        await DueAgainAsync(order);

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|3");
        (await LateAsync(order)).ShouldBe("reported|returned");
    }

    [Fact]
    public async Task A_late_payment_a_notification_reported_is_returned_by_the_next_pass()
    {
        // What ApplyNotificationHandler leaves: the report made, and a check owed at once.
        Guid order = await SeedAsync("Cancelled", "psp_1", Due, cancelled: true);
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET PaidAfterCancellationReportedAt = {1} WHERE OrderId = {0}",
            order,
            Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);

        (await LateAsync(order)).ShouldBe("reported|returned");
        (await ReportsAsync()).ShouldBe(0, "the notification's unit staged the report; the check adds none");
    }

    [Fact]
    public async Task A_cancelled_payment_still_pending_is_checked_until_its_grace_ends()
    {
        Guid recent = await SeedAsync("Cancelled", "psp_03_a", Due, cancelled: true);
        Guid old = await SeedAsync("Cancelled", "psp_03_b", Now.AddHours(-25), cancelled: true);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe(
            [ReconciliationOutcomes.Closed, ReconciliationOutcomes.Pending],
            ignoreOrder: true);

        (await RowAsync(recent)).ShouldBe($"Cancelled|{Now.AddMinutes(1):O}|unleased|1");
        (await RowAsync(old)).ShouldBe("Cancelled|none|unleased|1");
    }

    [Fact]
    public async Task A_pending_payment_start_never_answered_has_start_issued_again()
    {
        Guid order = await SeedAsync("Pending", "", Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Restarted]);

        (await RowAsync(order)).ShouldBe("Authorised|none|unleased|1");
        fixture.Provider.LogEntries
            .Count(e => e.RequestMessage?.Method == "POST")
            .ShouldBe(1, "Start, under the key the first attempt carried");
    }

    [Fact]
    public async Task A_cancelled_payment_with_no_reference_is_asked_about_by_its_start_key()
    {
        Guid order = await SeedAsync("Cancelled", "", Due, cancelled: true, order: Unheld);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Unheld]);

        // ADR-253: nothing is opened for a cancelled order, and a payment that appears late is still found.
        (await RowAsync(order)).ShouldBe($"Cancelled|{Now.AddMinutes(1):O}|unleased|1");
        fixture.Provider.LogEntries.Select(e => $"{e.RequestMessage?.Method} {e.RequestMessage?.AbsolutePath}")
            .ShouldBe(["GET /v2/capabilities", $"GET /v2/starts/start:{order}"]);
    }

    [Fact]
    public async Task A_cancelled_payment_nothing_is_held_for_is_checked_no_more_once_its_grace_ends()
    {
        Guid order = await SeedAsync("Cancelled", "", Now.AddHours(-25), cancelled: true, order: Unheld);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Closed]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        fixture.Provider.LogEntries.ShouldAllBe(e => e.RequestMessage!.Method == "GET");
    }

    [Fact]
    public async Task A_cancelled_payment_its_provider_holds_under_the_key_is_started_again_and_undone()
    {
        // The simulator holds a payment for a key ending so; the replayed Start is what names it to the void.
        Guid order = await SeedAsync("Cancelled", "", Due, cancelled: true, order: Held);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Restarted]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage?.Method == "POST")
            .Select(e => e.RequestMessage!.AbsolutePath.Split('/')[^1])
            .ShouldBe(["payments", "void"]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(1500)]
    public async Task A_captured_payment_whose_reference_was_never_recorded_is_refunded_from_the_read_by_key(
        int openedMinutesBefore)
    {
        Guid order = await SeedAsync(
            "Cancelled",
            "",
            Now.AddMinutes(-openedMinutesBefore),
            cancelled: true,
            order: Held);
        CapturedUnderKey(order);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);
        (await Pass(worker)).ShouldBeEmpty();

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        (await LateAsync(order)).ShouldBe("reported|returned");
        (await ReportsAsync()).ShouldBe(1);
        PostsShouldBeTheLateRefund(order);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = CONCAT(RefundId, '|', Status, '|', Reason) FROM payments.Refunds WHERE OrderId = {0}",
            order)).ShouldBe(
                $"{RefundRequest.LateRefundId(order)}|Succeeded|{DeclineReasons.OrderCancelled}",
                StringCompareShould.IgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ended_attempts_captured_payment_with_no_reference_is_refunded_and_its_end_said_once(bool said)
    {
        Guid order = await SeedAsync("Cancelled", "", Due, order: Held);
        await EndedAsync(order, Now.AddMinutes(-5), said ? Now.AddMinutes(-4) : null);
        CapturedUnderKey(order);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        (await EndSaidAsync(order)).ShouldBe(said ? Now.AddMinutes(-4) : Now);
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(said ? 0 : 1);
        (await ReportsAsync()).ShouldBe(0, "the order goes on, so no person reviews it");
        PostsShouldBeTheLateRefund(order);
    }

    /// <summary>The refund alone, since a void of the captured payment is refused and a Start would replay.</summary>
    private void PostsShouldBeTheLateRefund(Guid order)
    {
        var post = fixture.Provider.LogEntries.Where(e => e.RequestMessage?.Method == "POST").ShouldHaveSingleItem();
        post.RequestMessage!.AbsolutePath.ShouldBe("/v2/payments/psp_06_a/refunds");
        post.RequestMessage.Body.ShouldNotBeNull().ShouldContain(RefundRequest.LateRefundId(order).ToString());
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(61, 1)]
    [InlineData(30, 1500)]
    [InlineData(61, 1500)]
    public async Task An_ended_attempt_nothing_is_held_for_says_so_once_no_start_can_be_in_flight(
        int endedSecondsAgo,
        int openedMinutesBefore)
    {
        // The last two are past the grace, whose last check must not leave the end unsaid, and once it is said is
        // the last.
        DateTimeOffset opened = Due.AddMinutes(-openedMinutesBefore);
        Guid order = await SeedAsync("Cancelled", "", opened, order: Unheld);
        await EndedAsync(order, Now.AddSeconds(-endedSecondsAgo));
        await using Factory worker = Worker();
        bool said = endedSecondsAgo > 60;

        bool closed = said && openedMinutesBefore > 60;

        (await Pass(worker)).ShouldBe([closed ? ReconciliationOutcomes.Closed : ReconciliationOutcomes.Unheld]);

        (await RowAsync(order)).ShouldBe(
            closed ? "Cancelled|none|unleased|1" : $"Cancelled|{Now.AddMinutes(1):O}|unleased|1");
        (await EndSaidAsync(order)).ShouldBe(said ? Now : null);
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(said ? 1 : 0);
        fixture.Provider.LogEntries.ShouldAllBe(e => e.RequestMessage!.Method == "GET");
    }

    [Theory]
    [InlineData(59, false)]
    [InlineData(60, true)]
    public async Task The_check_an_unsettled_end_makes_due_is_the_one_that_says_it(int endedSecondsAgo, bool said)
    {
        // Twelve failed checks would have put the next one a quarter of an hour away.
        using ActivityListener listener = Listen([]);
        Guid order = await SeedAsync("Pending", "", Due, attempts: 12, order: Unheld);
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET NextCheckAt = {1} WHERE OrderId = {0}",
            order,
            Now.AddMinutes(14));
        DateTimeOffset ended = Now.AddSeconds(-endedSecondsAgo);
        await InTraceAsync(async db =>
            (await FindAsync(db, order)).EndAttempt(ended, settled: false).ShouldBeTrue());
        await EndedAsync(order, ended, said: null);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe(said ? [ReconciliationOutcomes.Unheld] : []);

        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(said ? 1 : 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1500)]
    public async Task Money_found_an_hour_after_an_attempts_end_was_said_goes_back_once_until_the_last_check(
        int openedMinutesBefore)
    {
        Guid order = await SeedAsync("Cancelled", "", Now.AddHours(-2).AddMinutes(-openedMinutesBefore), order: Held);
        await EndedAsync(order, Now.AddMinutes(-61), said: Now.AddMinutes(-60));
        await NextAttemptAsync(order);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Restarted]);
        (await Pass(worker)).ShouldBeEmpty();

        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage?.Method == "POST")
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"][0])
            .ShouldBe([$"start:{order}", $"void:{order}"]);
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(0, "it was said an hour ago");
        (await ReportsAsync()).ShouldBe(0);
        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = STRING_AGG(CONCAT(Sequence, Status, IIF(Reference IS NULL, '', '+'),
                IIF(NextCheckAt IS NULL, '', '!')), ';') WITHIN GROUP (ORDER BY Sequence)
            FROM payments.PaymentIntents
            WHERE OrderId = {0}
            """,
            order)).ShouldBe("-1Authorised+;0Cancelled+");
    }

    [Fact]
    public async Task An_ended_attempt_that_has_said_so_is_checked_until_its_grace_ends()
    {
        Guid recent = await SeedAsync("Cancelled", "", Now.AddHours(-23), order: Unheld);
        Guid old = await SeedAsync("Cancelled", "", Now.AddHours(-24));
        foreach (Guid order in (Guid[])[recent, old])
            await EndedAsync(order, Now.AddHours(-22), said: Now.AddHours(-21));
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Closed, ReconciliationOutcomes.Unheld]);

        (await RowAsync(recent)).ShouldBe($"Cancelled|{Now.AddMinutes(1):O}|unleased|1");
        (await RowAsync(old)).ShouldBe("Cancelled|none|unleased|1");
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(0);
    }

    [Fact]
    public async Task An_ended_attempt_its_provider_holds_under_the_key_is_undone_and_then_says_so()
    {
        Guid order = await SeedAsync("Cancelled", "", Due, order: Held);
        await EndedAsync(order, Now.AddSeconds(-5));
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Restarted]);

        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(1);
        fixture.Provider.LogEntries
            .Where(e => e.RequestMessage?.Method == "POST")
            .Select(e => e.RequestMessage!.AbsolutePath.Split('/')[^1])
            .ShouldBe(["payments", "void"]);
    }

    [Theory]
    [InlineData("psp_1", "void")]
    [InlineData("psp_06_a", "refunds")]
    public async Task Late_money_for_an_ended_attempt_goes_back_with_no_review_and_leaves_the_next_attempt(
        string reference,
        string undone)
    {
        Guid order = await SeedAsync("Cancelled", reference, Due);
        await EndedAsync(order, Now.AddMinutes(-5), said: Now.AddMinutes(-5));
        await NextAttemptAsync(order);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Returned]);

        var call = fixture.Provider.LogEntries.Where(e => e.RequestMessage?.Method == "POST").ShouldHaveSingleItem();
        call.RequestMessage!.AbsolutePath.ShouldBe($"/v2/payments/{reference}/{undone}");
        if (undone == "refunds")
        {
            call.RequestMessage.Body.ShouldNotBeNull().ShouldContain("\"repriced\"");
            (await fixture.ScalarAsync<string>(
                "SELECT Value = Reason FROM payments.Refunds WHERE OrderId = {0}",
                order)).ShouldBe(DeclineReasons.Repriced);
        }

        (await LateAsync(order)).ShouldBe("reported|returned");
        (await ReportsAsync()).ShouldBe(0, "the order goes on, so no person reviews it");
        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = CONCAT(Status, '|', Amount, '|', DeclineReason, '|', CheckAttempts)
            FROM payments.PaymentIntents
            WHERE OrderId = {0} AND Sequence = -1
            """,
            order)).ShouldBe("Authorised|56.0000||0");
    }

    [Fact]
    public async Task Late_money_for_an_ended_attempt_its_provider_will_not_return_is_counted_unreturned()
    {
        Guid order = await SeedAsync("Cancelled", "psp_06_09_a", Due);
        await EndedAsync(order, Now.AddMinutes(-5), said: Now.AddMinutes(-5));
        await using Factory worker = Worker();
        List<(string Instrument, string? Outcome)> seen = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ReconciliationMetrics.MeterName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((i, _, tags, _) => seen.Add((i.Name, Tag(tags, "outcome"))));
        listener.Start();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Unreturned]);

        seen.ShouldContain(("payments.reconciliation", ReconciliationOutcomes.Unreturned));
        (await LateAsync(order)).ShouldBe("reported|owed");
        (await RowAsync(order)).ShouldBe($"Cancelled|{Now.AddMinutes(15):O}|unleased|1");
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(10, true)]
    [InlineData(1500, false)]
    public async Task An_ended_attempts_money_a_person_returned_elsewhere_leaves_its_end_said_once(
        int openedMinutesBefore,
        bool said)
    {
        Guid order = await SeedAsync("Cancelled", "psp_06_09_a", Now.AddMinutes(-openedMinutesBefore));
        await EndedAsync(order, Now.AddMinutes(-5), said ? Now.AddMinutes(-4) : null);
        await using Factory worker = Worker();
        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Unreturned]);
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(0, "its money is still held");

        await RecordReturnByHandAsync(order);

        // The provider still shows the money taken, so only the recorded return can end this.
        (await Pass(worker)).ShouldBe(said ? [] : [ReconciliationOutcomes.Returned]);
        (await Pass(worker)).ShouldBeEmpty();
        (await RowAsync(order)).ShouldBe($"Cancelled|none|unleased|{(said ? 1 : 2)}");
        (await EndSaidAsync(order)).ShouldBe(said ? Now.AddMinutes(-4) : Now);
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(said ? 0 : 1);
        fixture.Provider.LogEntries.Count(e => e.RequestMessage?.Method == "POST")
            .ShouldBe(1, "the refused refund is not sent again");
    }

    [Fact]
    public async Task A_cancelled_orders_money_a_person_returned_elsewhere_is_asked_about_no_more()
    {
        Guid order = await SeedAsync("Cancelled", "psp_06_09_a", Due, cancelled: true);
        await using Factory worker = Worker();
        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Unreturned]);

        await RecordReturnByHandAsync(order);

        (await Pass(worker)).ShouldBeEmpty();
        (await RowAsync(order)).ShouldBe("Cancelled|none|unleased|1");
        (await StagedAsync("PaymentAttemptEnded")).ShouldBe(0);
    }

    [Fact]
    public async Task An_intent_no_check_can_tell_anything_about_is_never_claimed()
    {
        // What a pod of the release before leaves behind: a settled intent still marked as owing a check
        // (ADR-252).
        await SeedAsync("Authorised", "psp_1", Due);
        await SeedAsync("Unreturned", "psp_06_a", Due);

        // ADR-258: nor money that was taken whose refunds are all settled, or that has none.
        Guid settled = await SeedAsync("Captured", "psp_06_b", Due);
        await RefundAsync(settled, "psp_06_b", "Succeeded");
        await SeedAsync("Captured", "psp_06_c", Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBeEmpty();

        fixture.Provider.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Captured", "succeeded", "Succeeded", "PaymentRefunded")]
    [InlineData("Captured", "failed", "Failed", "PaymentRefundFailed")]
    [InlineData("Unreturned", "failed", "Failed", "PaymentRefundFailed")]
    public async Task An_accepted_refund_its_provider_settled_is_settled_without_a_notification_and_checked_no_more(
        string status,
        string shown,
        string settled,
        string published)
    {
        // ADR-258: the claim asks about money that was taken while a refund of it is only accepted.
        Guid order = await SeedAsync(status, "psp_r_1", Due, attempts: 2);
        Guid refund = await RefundAsync(order, "psp_r_1", "Accepted");
        Reads("psp_r_1", refund, shown);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        (await RowAsync(order)).ShouldBe($"{status}|none|unleased|3");
        (await fixture.ScalarAsync<string>("SELECT Value = Status FROM payments.Refunds WHERE RefundId = {0}", refund))
            .ShouldBe(settled);
        (await fixture.OutboxAsync())
            .ShouldHaveSingleItem()
            .MessageType.ShouldEndWith(published);
    }

    [Fact]
    public async Task Each_payment_of_an_order_is_claimed_asked_about_and_released_by_itself()
    {
        // ADR-372: the first payment is settled and owes no check; its supplement is the one that waits.
        Guid order = await SeedAsync("Authorised", "psp_1", Due);
        await fixture.ExecuteAsync(
            """
            UPDATE payments.PaymentIntents SET NextCheckAt = NULL WHERE OrderId = {0};
            INSERT INTO payments.PaymentSupplements (OrderId, Sequence, Amount, Currency) VALUES ({0}, 1, 42.10, 'EUR');
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, CreatedAt, NextCheckAt, CheckAttempts)
            VALUES ({0}, 1, 'Pending', 42.10, 'EUR', 'default', 'psp_2', {1}, {1}, 0);
            """,
            order,
            Due);
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = STRING_AGG(CONCAT(Sequence, Status, CheckAttempts, IIF(LockedUntil IS NULL, '', '!')), ';')
                WITHIN GROUP (ORDER BY Sequence)
            FROM payments.PaymentIntents
            WHERE OrderId = {0}
            """,
            order)).ShouldBe("0Authorised0;1Authorised1");
        (await StagedAsync("SupplementaryPaymentAuthorised")).ShouldBe(1);
        (await StagedAsync(".PaymentAuthorised")).ShouldBe(0);
    }

    [Fact]
    public async Task A_one_step_refund_its_provider_settled_later_declines_the_payment_it_was_kept_for()
    {
        // ADR-246 kept the money for a person; the loop is what learns it went back after all.
        Guid order = Guid.NewGuid();
        await SeedAsync("Unreturned", "psp_r_1", Due, order: order);
        Guid refund = await RefundAsync(
            order,
            "psp_r_1",
            "Accepted",
            Payments.Application.Provider.RefundRequest.OneStepRefundId(order));
        Reads("psp_r_1", refund, "succeeded");
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        (await RowAsync(order)).ShouldBe("Declined|none|unleased|1");
    }

    [Fact]
    public async Task An_accepted_refund_its_provider_has_not_settled_is_asked_about_again_and_is_no_pending_payment()
    {
        Guid order = await SeedAsync("Captured", "psp_r_1", Due);
        Guid refund = await RefundAsync(order, "psp_r_1", "Accepted");
        Reads("psp_r_1", refund, "accepted");
        await using Factory worker = Worker();
        List<string> instruments = [];

        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ReconciliationMetrics.MeterName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((i, _, _, _) => instruments.Add(i.Name));
        listener.Start();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Pending]);

        (await RowAsync(order)).ShouldBe($"Captured|{Now.AddMinutes(1):O}|unleased|1");
        (await fixture.OutboxAsync()).ShouldBeEmpty();
        instruments.ShouldNotContain(
            "payments.reconciliation.pending.age",
            "PaymentPendingOverdue reads payments waiting on a verdict, and this one has its money");
    }

    [Fact]
    public async Task A_full_batch_does_not_start_the_next_pass_before_its_tick()
    {
        // ADR-252: the batch and the tick are what a provider is asked at, backlog or none.
        typeof(ReconciliationWorker)
            .GetProperty("PassFilled", BindingFlags.Instance | BindingFlags.NonPublic)!
            .DeclaringType.ShouldNotBe(typeof(ReconciliationWorker));
    }

    [Theory]
    [InlineData("LeaseSeconds", "799")]
    [InlineData("Tick", "1.00:00:01")]
    [InlineData("MaxInterval", "30.00:00:01")]
    [InlineData("ClaimBatchSize", "0")]
    [InlineData("RefundOverdueAge", "00:00:00")]
    [InlineData("RefundOverdueAge", "365.00:00:01")]
    [InlineData("CollectionOverdueAge", "00:00:00")]
    [InlineData("CollectionOverdueAge", "365.00:00:01")]
    public async Task A_pace_the_loop_cannot_run_at_refuses_the_host_and_names_its_key(string key, string value)
    {
        await using Factory worker = new(fixture.ConnectionString, "http://psp.invalid/", key, value);

        OptionsValidationException refused = Should.Throw<OptionsValidationException>(() => worker.Services);

        refused.Message.ShouldContain($"{ReconciliationOptions.SectionName}:{key}");
    }

    [Fact]
    public async Task Money_a_restart_finds_unreturned_is_counted_for_a_person_and_not_as_an_outage()
    {
        Guid order = await SeedAsync("Pending", "", Due);
        await using Factory worker = new(fixture.ConnectionString, fixture.Provider.Urls[0] + "/", mismatch: true);

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Mismatch]);

        (await RowAsync(order)).ShouldBe($"Pending|{Now.AddMinutes(15):O}|unleased|1");
    }

    [Fact]
    public async Task A_row_another_replica_holds_is_passed_over_until_its_lease_lapses()
    {
        Guid held = await SeedAsync("Pending", "psp_1", Due, lockedUntil: Now.AddSeconds(30));
        Guid lapsed = await SeedAsync("Pending", "psp_1b", Due, lockedUntil: Now.AddSeconds(-1));
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationOutcomes.Settled]);

        (await RowAsync(held)).ShouldStartWith("Pending|");
        (await RowAsync(lapsed)).ShouldStartWith("Authorised|");
    }

    [Fact]
    public async Task A_check_made_due_while_the_row_was_claimed_keeps_its_time()
    {
        Guid order = await SeedAsync("Pending", "psp_moved", Due);
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/psp_moved").UsingGet())
            .AtPriority(1)
            .RespondWith(Response.Create()
                .WithHeader("Content-Type", "application/json")
                .WithBody(_ =>
                {
                    // What a notification applied during the check leaves: due at once, for what it reported.
                    fixture.ExecuteAsync(
                        "UPDATE payments.PaymentIntents SET NextCheckAt = {1} WHERE OrderId = {0}",
                        order,
                        Now).GetAwaiter().GetResult();
                    return "{\"reference\":\"psp_moved\",\"status\":\"pending\",\"authorisedMinor\":0," +
                        "\"capturedMinor\":0,\"currency\":\"EUR\",\"refunds\":[]}";
                }));
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldHaveSingleItem();

        (await RowAsync(order)).ShouldBe($"Pending|{Now:O}|unleased|1");
    }

    [Fact]
    public async Task Late_money_whose_return_faults_backs_the_row_off()
    {
        Guid order = await SeedAsync("Cancelled", "psp_1", Due, cancelled: true);
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/psp_1/void").UsingPost())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(503));
        await using Factory worker = Worker();

        (await Pass(worker)).ShouldBe([ReconciliationWorker.Fault]);

        (await RowAsync(order)).ShouldBe($"Cancelled|{Now.AddMinutes(1):O}|unleased|1");
    }

    [Fact]
    public async Task Two_replicas_passing_at_once_ask_about_each_payment_once()
    {
        for (int i = 0; i < 8; i++)
            await SeedAsync("Pending", $"psp_03_{i}", Due);

        await using Factory first = Worker();
        await using Factory second = Worker();

        IReadOnlyList<string>[] passes = await Task.WhenAll(Pass(first), Pass(second));

        passes.Sum(p => p.Count).ShouldBe(8);
        fixture.Provider.LogEntries.Count(e => e.RequestMessage?.Method == "GET").ShouldBe(8);
    }

    [Fact]
    public async Task A_pass_takes_no_more_than_its_batch()
    {
        for (int i = 0; i < 12; i++)
            await SeedAsync("Pending", $"psp_03_{i}", Due);

        await using Factory worker = Worker();

        (await Pass(worker)).Count.ShouldBe(10);
        (await Pass(worker)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Each_check_is_counted_by_channel_and_outcome_and_a_pending_payments_age_recorded()
    {
        await SeedAsync("Pending", "psp_03_wait", Due);
        await using Factory worker = Worker();
        List<(string Instrument, double Value, string? Outcome)> seen = [];

        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ReconciliationMetrics.MeterName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) => seen.Add((i.Name, v, Tag(tags, "outcome"))));
        listener.SetMeasurementEventCallback<double>((i, v, tags, _) => seen.Add((i.Name, v, Tag(tags, "channel"))));
        listener.Start();

        await Pass(worker);

        seen.ShouldContain(("payments.reconciliation", 1d, ReconciliationOutcomes.Pending));
        seen.ShouldContain(("payments.reconciliation.pending.age", 600d, "default"));
    }

    [Fact]
    public async Task A_refund_accepted_for_longer_than_its_age_is_counted_until_it_settles()
    {
        // ADR-260: by the refund's own row, whatever its payment's status and whether or not a check is owed.
        DateTimeOffset old = Now - new ReconciliationOptions().RefundOverdueAge - TimeSpan.FromMinutes(1);
        Guid asked = await SeedAsync("Captured", "psp_r_1", old);
        await RefundAsync(asked, "psp_r_1", "Accepted", requestedAt: old);
        Guid unasked = await SeedAsync("Cancelled", "psp_r_2", old);
        Guid forgotten = await RefundAsync(unasked, "psp_r_2", "Accepted", requestedAt: old);
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET NextCheckAt = NULL WHERE OrderId = {0};",
            unasked);

        Guid young = await SeedAsync("Captured", "psp_r_3", old);
        await RefundAsync(young, "psp_r_3", "Accepted", requestedAt: old.AddMinutes(2));
        Guid ended = await SeedAsync("Captured", "psp_r_4", old);
        await RefundAsync(ended, "psp_r_4", "Succeeded", requestedAt: old);
        await RefundAsync(ended, "psp_r_4", "Failed", requestedAt: old);
        await using Factory worker = Worker();

        Overdue(Refunds, worker).ShouldBe([2]);

        await fixture.ExecuteAsync("UPDATE payments.Refunds SET Status = 'Succeeded' WHERE RefundId = {0};", forgotten);
        Overdue(Refunds, worker).ShouldBe([1]);
    }

    [Fact]
    public async Task No_refund_overdue_reads_zero_and_the_age_is_the_deployments()
    {
        Guid order = await SeedAsync("Captured", "psp_r_1", Due);
        await RefundAsync(order, "psp_r_1", "Accepted");
        await using Factory standing = Worker();
        await using Factory hasty = new(
            fixture.ConnectionString,
            fixture.Provider.Urls[0] + "/",
            nameof(ReconciliationOptions.RefundOverdueAge),
            "00:05:00");

        Overdue(Refunds, standing).ShouldBe([0], "none overdue is a value, not an absent series");
        Overdue(Refunds, hasty).ShouldBe([1]);
    }

    [Fact]
    public async Task An_overdue_read_that_fails_is_absent_rather_than_a_healthy_zero()
    {
        await using PaymentsWorkerFactory worker = new(HostSmokeTests.UnreachableSql);

        Overdue(Refunds, worker).ShouldBeEmpty();
        Overdue(Collections, worker).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_payment_due_on_delivery_is_counted_from_its_opening_until_its_channel_reports()
    {
        // ADR-281: whether or not the order left or arrived, which Payments is not told of.
        DateTimeOffset old = Now - new ReconciliationOptions().CollectionOverdueAge - TimeSpan.FromMinutes(1);
        Guid collected = await SeedAsync("OnDelivery", "order_1", old);
        Guid refused = await SeedAsync("OnDelivery", "order_2", old);
        Guid cancelled = await SeedAsync("OnDelivery", "order_3", old);
        await SeedAsync("OnDelivery", "order_4", old.AddMinutes(2));
        await SeedAsync("Authorised", "psp_c_5", old);

        // With no order row to say it was cancelled, it is owed.
        Guid bare = await SeedAsync("OnDelivery", "order_6", old);
        await fixture.ExecuteAsync("DELETE FROM payments.PaymentOrders WHERE OrderId = {0};", bare);
        await using Factory worker = Worker();

        Overdue(Collections, worker).ShouldBe([4]);

        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET Status = 'Captured' WHERE OrderId = {0};",
            collected);
        Overdue(Collections, worker).ShouldBe([3]);

        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentIntents SET CaptureFailedAt = {1} WHERE OrderId = {0};",
            refused,
            Now);
        Overdue(Collections, worker).ShouldBe([2], "a reported refusal has its review (ADR-271)");

        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentOrders SET CancelledAt = {1} WHERE OrderId = {0};",
            cancelled,
            Now);
        Overdue(Collections, worker).ShouldBe([1], "a cancelled order's intent stays OnDelivery and owes nothing");
    }

    [Fact]
    public async Task No_collection_overdue_reads_zero_and_the_age_is_the_deployments()
    {
        await SeedAsync("OnDelivery", "order_1", Due);
        await using Factory standing = Worker();
        await using Factory hasty = new(
            fixture.ConnectionString,
            fixture.Provider.Urls[0] + "/",
            nameof(ReconciliationOptions.CollectionOverdueAge),
            "00:05:00");

        Overdue(Collections, standing).ShouldBe([0], "none overdue is a value, not an absent series");
        Overdue(Collections, hasty).ShouldBe([1]);
    }

    /// <summary>What this host's named gauge reports in one collection, by its own meter factory's meter.</summary>
    private static List<int> Overdue(string gauge, PaymentsWorkerFactory worker)
    {
        worker.Services.GetRequiredService<ReconciliationMetrics>();
        IMeterFactory factory = worker.Services.GetRequiredService<IMeterFactory>();
        List<int> read = [];

        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == gauge && ReferenceEquals(instrument.Meter.Scope, factory))
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => read.Add(value));
        listener.Start();
        listener.RecordObservableInstruments();

        return read;
    }

    [Fact]
    public async Task The_pending_age_is_exported_with_the_overdue_age_as_a_bucket_bound()
    {
        await using Factory worker = Worker();
        List<Instrument> published = [];

        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, _) =>
        {
            if (instrument.Meter.Name == ReconciliationMetrics.MeterName)
                published.Add(instrument);
        };
        listener.Start();

        // Resolving it builds the instruments; §13.6's rule reads the histogram at this bound and at no other.
        worker.Services.GetRequiredService<ReconciliationMetrics>();

        // A listener hears every host in the process, and another case's worker publishes the same meter.
        List<Histogram<double>> ages = [.. published.ToArray().OfType<Histogram<double>>()];
        ages.ShouldNotBeEmpty();
        foreach (Histogram<double> age in ages)
        {
            age.Advice.ShouldNotBeNull().HistogramBucketBoundaries.ShouldNotBeNull()
                .ShouldContain(ReconciliationMetrics.Overdue.TotalSeconds);
        }
    }

    private static string? Tag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
    {
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (tag.Key == name)
                return tag.Value as string;
        }

        return null;
    }

    /// <summary>A placed order and its intent, opened at <paramref name="createdAt"/> and owed a check since.</summary>
    private async Task<Guid> SeedAsync(
        string status,
        string reference,
        DateTimeOffset createdAt,
        bool cancelled = false,
        int attempts = 0,
        DateTimeOffset? lockedUntil = null,
        Guid? order = null)
    {
        order ??= Guid.NewGuid();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt, CancelledAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {1}, CASE WHEN {2} = 1 THEN {1} END);

            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, NextCheckAt, CheckAttempts,
                 LockedUntil)
            VALUES ({0}, {3}, 42.10, 'EUR', 'default', NULLIF({4}, ''), {1}, {1}, {5},
                CASE WHEN {6} = 1 THEN {7} END);
            """,
            order,
            createdAt,
            cancelled ? 1 : 0,
            status,
            reference,
            attempts,
            lockedUntil is null ? 0 : 1,
            lockedUntil ?? Now);

        return order.Value;
    }

    /// <summary>A refund of the order as ADR-258 keeps it, asked for when the order's check fell due.</summary>
    private async Task<Guid> RefundAsync(
        Guid order,
        string reference,
        string status,
        Guid? id = null,
        DateTimeOffset? requestedAt = null)
    {
        id ??= Guid.NewGuid();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
            VALUES
                ({0}, {1}, 'Refund', {2}, N'goodwill', {3}, 10.00, 'EUR', {4},
                 CASE WHEN {2} = 'Accepted' THEN NULL ELSE {4} END);
            """,
            id,
            order,
            status,
            reference,
            requestedAt ?? Due);

        return id.Value;
    }

    /// <summary>Has the simulator read the payment as captured with the one refund in the status given.</summary>
    private void Reads(string reference, Guid refund, string status, int minor = 1000) =>
        fixture.Provider
            .Given(Request.Create().WithPath($"/v2/payments/{reference}").UsingGet())
            .AtPriority(1)
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(
                    $"{{\"reference\":\"{reference}\",\"status\":\"captured\",\"authorisedMinor\":4210," +
                    "\"capturedMinor\":4210,\"currency\":\"EUR\",\"refunds\":[{" +
                    $"\"refundId\":\"{refund}\",\"status\":\"{status}\",\"amountMinor\":{minor}}}]}}"));

    /// <summary>Has the provider hold a captured payment under the order's start key, and refuse every void.</summary>
    private void CapturedUnderKey(Guid order)
    {
        fixture.Provider
            .Given(Request.Create().WithPath($"/v2/starts/start:{order}").UsingGet())
            .AtPriority(1)
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(
                    "{\"reference\":\"psp_06_a\",\"status\":\"captured\",\"authorisedMinor\":4210," +
                    "\"capturedMinor\":4210,\"currency\":\"EUR\",\"refunds\":[]}"));
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/*/void").UsingPost())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(409));
    }

    /// <summary>Makes the seeded payment an attempt a new price ended, as the unit that ends it writes both.</summary>
    /// <param name="said">When its end was said; null while it is not.</param>
    private Task EndedAsync(Guid order, DateTimeOffset endedAt, DateTimeOffset? said = null) =>
        fixture.ExecuteAsync(
            """
            UPDATE payments.PaymentIntents
            SET DeclineReason = 'repriced', EndSaidAt = CASE WHEN {2} = 1 THEN {3} END
            WHERE OrderId = {0};
            UPDATE payments.PaymentOrders SET EndedAttempt = 1, AttemptEndedAt = {1} WHERE OrderId = {0};
            """,
            order,
            endedAt,
            said is null ? 0 : 1,
            said ?? Now);

    /// <summary>The order's second attempt, authorised at its new price and owed no check.</summary>
    private Task NextAttemptAsync(Guid order) =>
        fixture.ExecuteAsync(
            """
            UPDATE payments.PaymentOrders
            SET Attempt = 2, TotalAmount = 56, AuthorisationAmount = 56
            WHERE OrderId = {0};
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({0}, -1, 'Authorised', 56, 'EUR', 'default', 'psp_live', {1});
            """,
            order,
            Now.AddMinutes(-4));

    /// <summary>The statement docs/runbooks/order-review.md gives, on this suite's clock.</summary>
    private Task RecordReturnByHandAsync(Guid order) =>
        fixture.ExecuteAsync(
            """
            UPDATE payments.PaymentIntents
            SET PaidAfterCancellationReturnedAt = {1},
                NextCheckAt = CASE WHEN DeclineReason = 'repriced' AND EndSaidAt IS NULL THEN {1} END
            WHERE OrderId = {0}
                AND Sequence = 0
                AND Status = 'Cancelled'
                AND PaidAfterCancellationReportedAt IS NOT NULL
                AND PaidAfterCancellationReturnedAt IS NULL;
            """,
            order,
            Now);

    private Task<DateTimeOffset?> EndSaidAsync(Guid order) =>
        fixture.ScalarAsync<DateTimeOffset?>(
            "SELECT Value = EndSaidAt FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);

    private Task DueAgainAsync(Guid order) =>
        fixture.ExecuteAsync("UPDATE payments.PaymentIntents SET NextCheckAt = {1} WHERE OrderId = {0}", order, Due);

    private Task<int> ReportsAsync() => StagedAsync("PaymentReportedAfterCancellation");

    private Task<int> RefundFailuresAsync() => StagedAsync("PaymentRefundFailed");

    private async Task<int> StagedAsync(string contract) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.EndsWith(contract, StringComparison.Ordinal));

    /// <summary>Whether money was reported for the intent after its cancellation, and whether it went back.</summary>
    private async Task<string> LateAsync(Guid order)
    {
        int reported = await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(PaidAfterCancellationReportedAt) FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);
        int returned = await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(PaidAfterCancellationReturnedAt) FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);

        return $"{(reported == 0 ? "unreported" : "reported")}|{(returned == 0 ? "owed" : "returned")}";
    }

    /// <summary>The intent's status, when it is next checked, whether it is leased, and its checks so far.</summary>
    private async Task<string> RowAsync(Guid order)
    {
        string status = await fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);
        DateTimeOffset? next = await fixture.ScalarAsync<DateTimeOffset?>(
            "SELECT Value = NextCheckAt FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);
        int leased = await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(LockedUntil) FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);
        int attempts = await fixture.ScalarAsync<int>(
            "SELECT Value = CheckAttempts FROM payments.PaymentIntents WHERE OrderId = {0}",
            order);

        return $"{status}|{(next is null ? "none" : next.Value.ToString("O"))}|" +
            $"{(leased == 0 ? "unleased" : "leased")}|{attempts}";
    }
}
