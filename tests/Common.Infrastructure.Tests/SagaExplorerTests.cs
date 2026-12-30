using Common.TestSupport;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary><see cref="SagaExplorer"/> on a saga small enough to know every ending of.</summary>
public sealed class SagaExplorerTests
{
    private const string LateReturn = "a loan was returned and never closed";

    private const string EndlessWait = "the saga waits for ever";

    private const string DeadCommand = "the desk never takes a command";

    private static readonly SagaLossRule<Shelf>[] Rules =
    [
        new(LateReturn, end => end.World is { IsReturned: true, IsClosed: false } && end.Faulted.Count == 0),
        new(EndlessWait, end => end.HasInstance),
        new(DeadCommand, end => end.Stuck.Any(message => message is HandOver))
    ];

    private static readonly string[] ShortestLateReturn =
    [
        "the saga takes LoanRequested: sends HandOver",
        "desk takes HandOver: hands the book over",
        "outside: the reader brings the book back",
        "the saga takes ReturnOverdue: sends nothing",
        "the saga takes ReturnOverdue: sends nothing and ends",
        "the saga takes BookReturned: has no instance, sends nothing"
    ];

    [Fact]
    public async Task A_loss_is_reported_with_a_shortest_sequence_that_reaches_it()
    {
        SagaExploration found = await ExploreAsync(new LoanSaga(faultsLateReturn: false));

        found.ShouldFindOnly(LateReturn);
        string[] steps = [.. found.Losses.ShouldHaveSingleItem().Steps.Select(step => step.ToString())];
        steps.Length.ShouldBe(ShortestLateReturn.Length, found.ToString());
        steps.ShouldBe(ShortestLateReturn, ignoreOrder: true, found.ToString());
    }

    [Fact]
    public async Task A_saga_that_faults_what_it_cannot_place_loses_nothing() =>
        (await ExploreAsync(new LoanSaga(faultsLateReturn: true))).ShouldFindOnly();

    [Fact]
    public async Task A_missing_instance_policy_taken_away_brings_its_loss_back()
    {
        SagaExploration found = await ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { DiscardedWithNoInstance = [typeof(BookReturned)] } });

        found.ShouldFindOnly(LateReturn);
    }

    [Fact]
    public async Task A_branch_taken_away_refuses_its_message_and_a_delivery_rule_sees_it()
    {
        SagaExploration found = await ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { Unhandled = [new(nameof(LoanSaga.Out), typeof(BookReturned))] } },
            new SagaDeliveryRule(
                "a return is refused",
                taking => taking is { Message: BookReturned, HadInstance: true, Fault: UnhandledEventException }));

        found.ShouldFindOnly("a return is refused");
        found.Losses.ShouldHaveSingleItem().Steps.Count.ShouldBe(4, found.ToString());
    }

    [Fact]
    public async Task A_branch_turned_into_an_ignore_takes_its_message_and_does_nothing()
    {
        SagaExploration found = await ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { Ignored = [new(nameof(LoanSaga.Out), typeof(BookReturned))] } });

        found.ShouldFindOnly(LateReturn);
    }

    [Fact]
    public async Task A_property_no_longer_recorded_is_as_a_new_instance_has_it()
    {
        // Reminded for ever, since each expiry is the first and arms the next, so the saga never gives up a loan.
        SagaExploration found = await ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { Unrecorded = [nameof(LoanState.IsReminded)] } });

        found.ShouldFindOnly();
        found.Endings.ShouldNotContain(ending => ending.Contains("IsClosed = False", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_taken_twice_is_tried_only_where_the_search_allows_it()
    {
        SagaDeliveryRule rule = new(
            "a second return finds nobody",
            taking => taking is { Message: BookReturned, IsRepeat: true, HadInstance: false });

        (await ExploreAsync(new LoanSaga(faultsLateReturn: true), deliveryRules: rule)).ShouldFindOnly();

        SagaExploration twice = await ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Duplicates = 1 },
            rule);
        twice.ShouldFindOnly(rule.Name);
        twice
            .Losses
            .ShouldHaveSingleItem()
            .Steps
            .Count(step => step.Received is BookReturned)
            .ShouldBe(2, twice.ToString());
    }

    [Fact]
    public void A_fault_planted_in_what_the_saga_does_not_have_is_refused()
    {
        Should.Throw<ArgumentException>(() => ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { Unrecorded = ["Nothing"] } }));
        Should.Throw<UnknownStateException>(() => ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { Ignored = [new("Nowhere", typeof(BookReturned))] } }));
        Should.Throw<ArgumentException>(() => ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { Ignored = [new(nameof(LoanSaga.Out), typeof(HandOver))] } }));
        Should.Throw<ArgumentException>(() => ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { Planted = new() { DiscardedWithNoInstance = [typeof(HandOver)] } }));
    }

    [Fact]
    public async Task An_instance_with_no_timer_left_to_end_its_wait_is_an_ending() =>
        (await ExploreAsync(new LoanSaga(faultsLateReturn: true, waitsTwice: false))).ShouldFindOnly(EndlessWait);

    [Fact]
    public async Task A_message_its_recipient_never_comes_to_take_is_part_of_the_ending()
    {
        SagaExploration found = await SagaExplorer.ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new Library { IsDeskClosed = true },
            Rules,
            ct: TestContext.Current.CancellationToken);

        found.ShouldFindOnly(DeadCommand);
    }

    [Fact]
    public async Task A_search_that_reaches_its_bound_says_so_and_does_not_pass()
    {
        SagaExploration found = await ExploreAsync(
            new LoanSaga(faultsLateReturn: true),
            new SagaSearch { MaximumSituations = 3 });

        found.IsComplete.ShouldBeFalse();
        found.ToString().ShouldStartWith("The search is incomplete: it stopped at 3 situations");
        Should.Throw<ShouldAssertException>(() => found.ShouldFindOnly());
    }

    [Fact]
    public async Task A_recorded_loss_that_is_gone_fails_as_a_new_one_does()
    {
        SagaExploration none = await ExploreAsync(new LoanSaga(faultsLateReturn: true));
        SagaExploration one = await ExploreAsync(new LoanSaga(faultsLateReturn: false));

        Should.Throw<ShouldAssertException>(() => none.ShouldFindOnly(LateReturn));
        Should.Throw<ShouldAssertException>(() => one.ShouldFindOnly());
    }

    [Fact]
    public async Task A_sequence_found_is_one_MassTransit_reaches_too()
    {
        SagaExploration found = await ExploreAsync(new LoanSaga(faultsLateReturn: false));
        IReadOnlyList<SagaStep> steps = found.Losses.ShouldHaveSingleItem().Steps;

        await using ServiceProvider provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddDelayedMessageScheduler();
                x.AddSagaStateMachine<LoanSaga, LoanState>().InMemoryRepository();
                x.UsingInMemory((context, cfg) =>
                {
                    cfg.UseDelayedMessageScheduler();
                    cfg.ConfigureEndpoints(context);
                });
            })
            // Last, so it wins over the registration that would build one.
            .AddSingleton(new LoanSaga(faultsLateReturn: false))
            .BuildServiceProvider(true);
        ITestHarness harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        // Told nothing of what to expect, so what comes back is MassTransit's word alone.
        IReadOnlyList<object> sent = await SagaReplay.RunAsync(
            harness,
            steps.Select(step => step with { Sent = [] }),
            TestContext.Current.CancellationToken);

        sent.ShouldBe(steps.SelectMany(step => step.Sent));
        harness
            .Published
            .Select<LoanClosed>(new CancellationToken(canceled: true))
            .ShouldBeEmpty("the sequence ends with the loan open");
    }

    [Fact]
    public async Task What_a_search_cannot_drive_stops_it_and_is_not_a_fault_of_the_saga()
    {
        NotSupportedException refusal = await Should.ThrowAsync<NotSupportedException>(() =>
            SagaExplorer.ExploreAsync(
                new LoanSaga(faultsLateReturn: true),
                new Library { LendsTwo = true },
                Rules,
                ct: TestContext.Current.CancellationToken));

        refusal.Message.ShouldContain("a second instance");
    }

    [Fact]
    public void An_instance_whose_copy_would_forget_a_property_is_refused() =>
        Should
            .Throw<ArgumentException>(() => SagaExplorer.ExploreAsync(
                new SealedSaga(),
                new Library(),
                Rules,
                ct: TestContext.Current.CancellationToken))
            .Message
            .ShouldContain(nameof(SealedState.Hidden));

    private static Task<SagaExploration> ExploreAsync(
        LoanSaga saga,
        SagaSearch? search = null,
        params SagaDeliveryRule[] deliveryRules) =>
        SagaExplorer.ExploreAsync(
            saga,
            new Library(),
            Rules,
            search,
            deliveryRules,
            TestContext.Current.CancellationToken);

    /// <summary>What the desk and the reader hold.</summary>
    public sealed record Shelf(bool IsOut, bool IsReturned, bool IsClosed);

    private sealed class Library : ISagaSurroundings<Shelf>
    {
        private static readonly Guid Loan = Guid.Parse("0b9f6a51-6c1f-4a52-9a53-0f6c2f1f7d11");

        public bool IsDeskClosed { get; init; }

        public bool LendsTwo { get; init; }

        public Shelf Start { get; } = new(false, false, false);

        public object Opening { get; } = new LoanRequested(Loan);

        public IEnumerable<string> SubscribersTo(object message) => message is LoanClosed ? ["desk"] : [];

        public IEnumerable<SagaReaction<Shelf>> Receive(Shelf world, string recipient, object message) =>
            message switch
            {
                _ when IsDeskClosed => [],
                HandOver => [new SagaReaction<Shelf>("hands the book over", world with { IsOut = true })],
                _ => [new SagaReaction<Shelf>("closes the loan", world with { IsClosed = true })]
            };

        public IEnumerable<SagaReaction<Shelf>> Act(Shelf world) =>
            world is { IsOut: true, IsReturned: false }
                ?
                [
                    new SagaReaction<Shelf>(
                        "the reader brings the book back",
                        world with { IsReturned = true },
                        LendsTwo ? new LoanRequested(Guid.Empty) : new BookReturned(Loan))
                ]
                : [];
    }

    public sealed record LoanRequested(Guid LoanId);

    public sealed record HandOver(Guid LoanId);

    public sealed record BookReturned(Guid LoanId);

    public sealed record LoanClosed(Guid LoanId);

    public sealed record ReturnOverdue(Guid LoanId);

    public sealed class LoanState : SagaStateMachineInstance
    {
        public Guid CorrelationId { get; set; }

        public string CurrentState { get; set; } = null!;

        public bool IsReminded { get; set; }

        public Guid? OverdueTokenId { get; set; }
    }

    /// <summary>Waits twice for a book, arming the second wait while it takes the first one's expiry.</summary>
    public sealed class LoanSaga : MassTransitStateMachine<LoanState>
    {
        public State Out { get; private set; } = null!;

        public Event<LoanRequested> Requested { get; private set; } = null!;

        public Event<BookReturned> Returned { get; private set; } = null!;

        public Schedule<LoanState, ReturnOverdue> Overdue { get; private set; } = null!;

        public LoanSaga(bool faultsLateReturn, bool waitsTwice = true)
        {
            InstanceState(x => x.CurrentState);
            Event(() => Requested, x => x.CorrelateById(m => m.Message.LoanId));
            Event(
                () => Returned,
                x =>
                {
                    x.CorrelateById(m => m.Message.LoanId);
                    if (faultsLateReturn)
                        x.OnMissingInstance(m => m.Fault());
                });
            Schedule(
                () => Overdue,
                x => x.OverdueTokenId,
                s =>
                {
                    s.Delay = TimeSpan.FromHours(1);
                    s.Received = e => e.CorrelateById(m => m.Message.LoanId);
                });

            Initially(
                When(Requested)
                    .Schedule(Overdue, ctx => new ReturnOverdue(ctx.Saga.CorrelationId))
                    .Send(new Uri("queue:desk"), ctx => new HandOver(ctx.Saga.CorrelationId))
                    .TransitionTo(Out));

            During(
                Out,
                When(Returned)
                    .Unschedule(Overdue)
                    .Publish(ctx => new LoanClosed(ctx.Saga.CorrelationId))
                    .Finalize(),
                When(Overdue.Received)
                    .IfElse(
                        ctx => ctx.Saga.IsReminded,
                        given => given.Finalize(),
                        first => first
                            .Then(ctx => ctx.Saga.IsReminded = true)
                            .If(
                                _ => waitsTwice,
                                again => again
                                    .Schedule(Overdue, ctx => new ReturnOverdue(ctx.Saga.CorrelationId)))));

            SetCompletedWhenFinalized();
        }
    }

    public sealed class SealedState : SagaStateMachineInstance
    {
        public Guid CorrelationId { get; set; }

        public string CurrentState { get; set; } = null!;

        public int Hidden { get; private set; }
    }

    public sealed class SealedSaga : MassTransitStateMachine<SealedState>
    {
        public SealedSaga() => InstanceState(x => x.CurrentState);
    }
}
