using System.Collections.Concurrent;
using Common.Application;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Persistence;
using Common.TestSupport;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Ordering.TestSupport.Outbox;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The outbox (§9.4), the inbox (§9.5) and the idempotency key (§8.5) while a process dies before each step
/// it takes, and the outbox and the key while it stalls there and another passes it.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class StoppedAtEachStepTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>More steps than any of these takes, so a run that never ends fails rather than hangs.</summary>
    private const int MostSteps = 30;

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_command_stopped_at_any_step_and_sent_again_is_done_once()
    {
        string[] stops = await AtEachStepAsync(async at =>
        {
            Guid command = Guid.CreateVersion7();
            SteppedClaims claims = new(fixture.IdempotencyClaims);
            StepRun run = await StepRun.StopAsync(at, () => SendAsync(claims, command));
            bool committed = run.Taken.Contains("COMMIT");
            await ShouldBeDoneAsync(command, committed ? 1 : 0, run);

            if (run.StoppedBefore is not null)
                await claims.EndLeaseAsync();

            Exception? refusal = await Record.ExceptionAsync(() =>
                SendAsync(new SteppedClaims(fixture.IdempotencyClaims), command));

            // Committed and never recorded in Redis, so only the marker knows (ADR-037); recorded, it is replayed.
            if (committed && run.StoppedBefore is not null)
                refusal.ShouldBeOfType<CommandAlreadyCommittedException>($"{run}");
            else
                refusal.ShouldBeNull($"{run}");

            await ShouldBeDoneAsync(command, 1, run);

            return run;
        });

        ShouldBeSteps(
            stops,
            "claim",
            "IdempotencyMarkers",
            "INSERT INTO ordering.TransactionProbe",
            "SAVE TRANSACTION",
            "[OutboxMessages]",
            "COMMIT",
            "complete the claim");
    }

    [Fact]
    public async Task A_command_that_stalls_at_any_step_while_its_retry_runs_is_done_once()
    {
        string[] stops = await AtEachStepAsync(async at =>
        {
            Guid command = Guid.CreateVersion7();
            SteppedClaims claims = new(fixture.IdempotencyClaims);
            Exception? retry = null;
            StepRun run = await StepRun.StallAsync(
                at,
                () => SendAsync(claims, command),
                async () =>
                {
                    await claims.EndLeaseAsync();
                    retry = await Record.ExceptionAsync(() =>
                        SendAsync(new SteppedClaims(fixture.IdempotencyClaims), command));
                },
                // The first attempt's uncommitted marker blocks the retry's.
                patience: TimeSpan.FromSeconds(1));

            (run.Fault is null || retry is null).ShouldBeTrue($"both were refused: {run.Fault} and {retry}");
            await ShouldBeDoneAsync(command, 1, run);

            return run;
        });

        ShouldBeSteps(
            stops,
            "claim",
            "IdempotencyMarkers",
            "INSERT INTO ordering.TransactionProbe",
            "SAVE TRANSACTION",
            "[OutboxMessages]",
            "COMMIT",
            "complete the claim");
    }

    [Fact]
    public async Task A_message_whose_consumer_stopped_at_any_step_is_handled_when_it_comes_again()
    {
        await using ServiceProvider provider = InboxHost();
        ITestHarness harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        PublishSteps published = new();
        using ConnectHandle observing = harness.Bus.ConnectPublishObserver(published);
        Relay relay = provider.GetRequiredService<Relay>();

        string[] stops = await AtEachStepAsync(async at =>
        {
            Guid message = Guid.CreateVersion7();
            StepRun run = await StepRun.StopAsync(at, () => relay.DeliverAsync(harness.Bus, message));
            bool committed = run.Taken.Contains("COMMIT");
            int answered = published.CountOf(message);

            (await DoneAsync(message)).ShouldBe(committed ? 1 : 0, $"{run}");
            if (!committed)
                answered.ShouldBe(0, $"nothing is said of work that was not kept: {run}");

            if (run.StoppedBefore is not null)
                (await fixture.InboxAsync(message)).ShouldBeEmpty($"recorded before it was handled: {run}");

            await relay.DeliverAsync(harness.Bus, message);

            // At least once, never lost: only a stop between the commit and the inbox row handles it twice (§9.5).
            bool again = committed && run.StoppedBefore is not null;
            (await DoneAsync(message)).ShouldBe(again ? 2 : 1, $"{run}");
            published.CountOf(message).ShouldBe(run.StoppedBefore is null ? 1 : answered + 1, $"{run}");
            (await fixture.InboxAsync(message)).ShouldHaveSingleItem();

            return run;
        });

        ShouldBeSteps(
            stops,
            "FROM [ordering].[InboxMessages]",
            "INSERT INTO ordering.TransactionProbe",
            "COMMIT",
            "publish WorkDone",
            "INSERT INTO [ordering].[InboxMessages]");
    }

    [Fact]
    public async Task A_row_whose_pass_stopped_at_any_step_is_published_by_a_later_one_under_the_same_id()
    {
        PublishSteps published = new();
        using ConnectHandle observing = Bus.ConnectPublishObserver(published);

        string[] stops = await AtEachStepAsync(async at =>
        {
            OutboxMessage row = OutboxRows.Broker(fixture, Guid.CreateVersion7());
            await fixture.StageOutboxAsync(row);
            StepRun run = await StepRun.StopAsync(at, fixture.ProcessOutboxBatchAsync);
            int before = published.CountOf(row.MessageId);
            (await RowAsync(row)).ProcessedAt.HasValue.ShouldBe(run.StoppedBefore is null, $"{run}");

            await fixture.ExpireOutboxLeasesAsync();
            await fixture.ProcessOutboxBatchAsync();

            (await RowAsync(row)).ProcessedAt.ShouldNotBeNull($"{run}");
            published.CountOf(row.MessageId).ShouldBe(run.StoppedBefore is null ? 1 : before + 1, $"{run}");

            return run;
        });

        ShouldBeSteps(stops, "WITH claimable", "publish OrderCancelled", "SET ProcessedAt");
    }

    [Fact]
    public async Task A_row_whose_pass_stalls_at_any_step_until_its_lease_ends_is_published_and_completed()
    {
        PublishSteps published = new();
        using ConnectHandle observing = Bus.ConnectPublishObserver(published);

        string[] stops = await AtEachStepAsync(async at =>
        {
            OutboxMessage row = OutboxRows.Broker(fixture, Guid.CreateVersion7());
            await fixture.StageOutboxAsync(row);
            StepRun run = await StepRun.StallAsync(at, fixture.ProcessOutboxBatchAsync, NextPassAsync);

            (await RowAsync(row)).ProcessedAt.ShouldNotBeNull($"{run}");
            bool twice = run.StoppedBefore is not null && at > 0;
            published.CountOf(row.MessageId).ShouldBe(twice ? 2 : 1, $"{run}");

            return run;
        });

        ShouldBeSteps(stops, "WITH claimable", "publish OrderCancelled", "SET ProcessedAt");
    }

    [Fact]
    public async Task A_failing_row_keeps_its_attempt_wherever_its_pass_stopped()
    {
        string[] stops = await AtEachStepAsync(async at =>
        {
            await fixture.ResetAsync();
            OutboxMessage row = OutboxRows.Poison(fixture);
            await fixture.StageOutboxAsync(row);
            StepRun run = await StepRun.StopAsync(at, fixture.ProcessOutboxBatchAsync);

            // Counted by the claim, so a pass that dies cannot bring a row back for ever (ADR-211).
            int attempts = run.Taken.Count > 0 ? 1 : 0;
            (await RowAsync(row)).Attempts.ShouldBe(attempts, $"{run}");

            await NextPassAsync();

            OutboxMessage after = await RowAsync(row);
            after.Attempts.ShouldBe(attempts + 1, $"{run}");
            after.LastError.ShouldNotBeNull($"{run}");
            after.ProcessedAt.ShouldBeNull($"{run}");

            return run;
        });

        ShouldBeSteps(stops, "WITH claimable", "LastError");
    }

    [Fact]
    public async Task A_pass_that_stalls_at_any_step_leaves_the_lease_of_the_pass_that_took_its_row()
    {
        string[] stops = await AtEachStepAsync(async at =>
        {
            await fixture.ResetAsync();
            OutboxMessage row = OutboxRows.Poison(fixture);
            await fixture.StageOutboxAsync(row);
            OutboxMessage? taken = null;
            StepRun run = await StepRun.StallAsync(
                at,
                fixture.ProcessOutboxBatchAsync,
                async () =>
                {
                    await NextPassAsync();
                    taken = await RowAsync(row);
                });

            // The later pass's back-off, which the stalled one's fail statement would have moved (ADR-217).
            OutboxMessage after = await RowAsync(row);
            if (taken is not null)
            {
                after.LockedUntil.ShouldBe(taken.LockedUntil, $"{run}");
                after.Attempts.ShouldBe(taken.Attempts, $"{run}");
            }

            return run;
        });

        ShouldBeSteps(stops, "WITH claimable", "LastError");
    }

    private IBus Bus => fixture.Factory.Services.GetRequiredService<IBus>();

    /// <summary>Runs it for each step in turn, until a run ends before it reaches the step asked for.</summary>
    /// <returns>The steps it was stopped before, in order.</returns>
    private static async Task<string[]> AtEachStepAsync(Func<int, Task<StepRun>> scenario)
    {
        List<string> stops = [];
        while (await scenario(stops.Count) is { StoppedBefore: { } step })
        {
            stops.Add(step);
            stops.Count.ShouldBeLessThan(MostSteps);
        }

        return [.. stops];
    }

    /// <summary>Holds what the runs were stopped before, so a step nobody announces any more fails here.</summary>
    private static void ShouldBeSteps(string[] stops, params string[] expected)
    {
        stops.Length.ShouldBe(expected.Length, string.Join(Environment.NewLine, stops));
        foreach ((string stop, string part) in stops.Zip(expected))
            stop.ShouldContain(part);
    }

    private async Task NextPassAsync()
    {
        await fixture.ExpireOutboxLeasesAsync();
        await fixture.ProcessOutboxBatchAsync();
    }

    private async Task<OutboxMessage> RowAsync(OutboxMessage row) =>
        (await fixture.OutboxAsync()).Single(candidate => candidate.MessageId == row.MessageId);

    /// <summary>One command through §8.5's claim and §6.3's unit of work, a write and a staged message its
    /// work.</summary>
    private async Task SendAsync(SteppedClaims claims, Guid id)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        CancellationToken ct = TestContext.Current.CancellationToken;
        IUnitOfWork unitOfWork = services.GetRequiredService<IUnitOfWork>();
        IdempotencyContext key = services.GetRequiredService<IdempotencyContext>();
        StoppedCommand command = new(id);
        IdempotencyBehavior<StoppedCommand, Result> claim =
            new(claims, services.GetRequiredService<ICurrentUser>(), key);
        TransactionBehavior<StoppedCommand, Result> unit = new(
            unitOfWork,
            services.GetRequiredService<IDomainEventDispatcher>(),
            services.GetRequiredService<IIdempotencyMarkerStore>(),
            key);

        await claim.HandleAsync(
            command,
            () => unit.HandleAsync(
                command,
                async () =>
                {
                    await WriteAsync(unitOfWork, id, ct);
                    await services
                        .GetRequiredService<IIntegrationEventPublisher>()
                        .StageAsync(new NoOpEvent { Note = $"{id}" }, OutboxLane.Local, ct);

                    return Result.Success();
                },
                ct),
            ct);
    }

    // A key of its own each time, so work done twice is two rows and not a refused insert.
    private static Task WriteAsync(IUnitOfWork unitOfWork, Guid of, CancellationToken ct) =>
        unitOfWork.ExecuteRawAsync(
            "INSERT INTO ordering.TransactionProbe (Id, Note) VALUES (@Id, @Note)",
            new { Id = Guid.CreateVersion7(), Note = $"{of}" },
            ct);

    private Task<int> DoneAsync(Guid id) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.TransactionProbe WHERE Note = {0}",
            $"{id}");

    private async Task ShouldBeDoneAsync(Guid command, int times, StepRun run)
    {
        (await DoneAsync(command)).ShouldBe(times, $"{run}");
        (await fixture.OutboxAsync())
            .Count(row => row.Payload.Contains($"{command}", StringComparison.Ordinal))
            .ShouldBe(times, $"{run}");
        (await fixture.IdempotencyMarkerCountAsync($"system:{StoppedCommand.OperationName}:{command}"))
            .ShouldBe(times, $"{run}");
    }

    /// <summary>§9.8's endpoint over this service's tables, on the in-memory transport.</summary>
    private ServiceProvider InboxHost()
    {
        ServiceCollection services = new();
        services.AddDbContext<OrderingDbContext>(o => o.UseSqlServer(fixture.ConnectionString));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<OrderingDbContext>());
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.AddLogging();
        services.AddSingleton<MessagingMetrics>();
        services.AddSingleton<Relay>();
        services.AddMassTransitTestHarness(x =>
        {
            x.AddConsumer<WorkConsumer>();
            x.UsingInMemory((context, cfg) => cfg.ReceiveEndpoint(
                "stopped-events",
                e =>
                {
                    e.UseConsumeFilter(typeof(RelayFilter<>), context);
                    e.UseInboxAndInMemoryOutbox(context);
                    e.ConfigureConsumer<WorkConsumer>(context);
                }));
        });

        return services.BuildServiceProvider(validateScopes: true);
    }

    public sealed record StoppedCommand(Guid CommandId) : ICommand<Result>, IIdempotentCommand
    {
        public static string OperationName => "tests.stopped";
    }

    public sealed record Work(Guid Id);

    public sealed record WorkDone(Guid Id);

    public sealed class WorkConsumer(IUnitOfWork unitOfWork) : IConsumer<Work>
    {
        public async Task Consume(ConsumeContext<Work> context)
        {
            await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await WriteAsync(unitOfWork, context.Message.Id, ct);

                    return Result.Success();
                },
                context.CancellationToken);
            await context.Publish(new WorkDone(context.Message.Id));
        }
    }

    /// <summary>Carries a run over the transport, which starts a consumer in a flow of its own.</summary>
    public sealed class Relay
    {
        private StepRun? _run;

        private TaskCompletionSource _ended = new();

        public async Task DeliverAsync(IBus bus, Guid message)
        {
            _run = StepRun.Running;
            _ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken ct = TestContext.Current.CancellationToken;

            // The test's own publish is no step of the consumer's.
            using (ExecutionContext.SuppressFlow())
                _ = Task.Run(() => bus.Publish(new Work(message), c => c.MessageId = message, ct), ct);

            await _ended.Task.WaitAsync(Budget, ct);
        }

        public async Task WithinAsync(Func<Task> work)
        {
            try
            {
                await (_run?.WithinAsync(work) ?? work());
            }
            finally
            {
                _ended.TrySetResult();
            }
        }
    }

    public sealed class RelayFilter<T>(Relay relay) : IFilter<ConsumeContext<T>>
        where T : class
    {
        public Task Send(ConsumeContext<T> context, IPipe<ConsumeContext<T>> next) =>
            relay.WithinAsync(() => next.Send(context));

        public void Probe(ProbeContext context) => context.CreateFilterScope("relay");
    }

    /// <summary>The claim store on real Redis, each call a step.</summary>
    private sealed class SteppedClaims(IIdempotencyStore inner) : IIdempotencyStore
    {
        private (string Key, string Token)? _held;

        /// <summary>What the lease's end does to a claim nobody completed (ADR-219).</summary>
        public Task EndLeaseAsync() =>
            _held is { } held
                ? inner.ReleaseAsync(held.Key, held.Token, CancellationToken.None)
                : Task.CompletedTask;

        public async Task<string?> TryClaimAsync(string key, TimeSpan lease, CancellationToken ct)
        {
            StepRun.Step("claim");
            string? token = await inner.TryClaimAsync(key, lease, ct);
            if (token is not null)
                _held = (key, token);

            return token;
        }

        public Task<IdempotencyEntry?> GetAsync(string key, CancellationToken ct)
        {
            StepRun.Step("read the claim");

            return inner.GetAsync(key, ct);
        }

        public async Task CompleteAsync(
            string key,
            string claim,
            string payload,
            TimeSpan afterLease,
            CancellationToken ct)
        {
            StepRun.Step("complete the claim");
            await inner.CompleteAsync(key, claim, payload, afterLease, ct);
        }

        public Task ReleaseAsync(string key, string claim, CancellationToken ct)
        {
            StepRun.Step("release the claim");

            return inner.ReleaseAsync(key, claim, ct);
        }

        public Task<IReadOnlyCollection<string>> UnheldAsync(
            IReadOnlyCollection<string> keys,
            CancellationToken ct) =>
            inner.UnheldAsync(keys, ct);
    }

    /// <summary>Makes each publish a step, and counts by id those that were made.</summary>
    private sealed class PublishSteps : IPublishObserver
    {
        private readonly ConcurrentQueue<Guid?> _published = new();

        public int CountOf(Guid id) => _published.Count(published => published == id);

        public Task PrePublish<T>(PublishContext<T> context)
            where T : class
        {
            StepRun.Step($"publish {typeof(T).Name}");

            return Task.CompletedTask;
        }

        public Task PostPublish<T>(PublishContext<T> context)
            where T : class
        {
            _published.Enqueue(context.Message switch
            {
                WorkDone done => done.Id,
                // What brings the work to its consumer, and no answer of it.
                Work => null,
                _ => context.MessageId
            });

            return Task.CompletedTask;
        }

        public Task PublishFault<T>(PublishContext<T> context, Exception exception)
            where T : class =>
            Task.CompletedTask;
    }
}
