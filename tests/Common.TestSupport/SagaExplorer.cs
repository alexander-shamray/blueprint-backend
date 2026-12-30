using System.Text.Json;
using MassTransit;

namespace Common.TestSupport;

/// <summary>Drives one saga instance through every order in which its messages and timers may arrive.</summary>
/// <remarks>Breadth first, so a loss comes with a shortest sequence. The saga's clock has to stand still, since each
/// delivery's outcome is kept and used again. A timer the saga cancelled is dropped, as MassTransit discards it on
/// arrival (ADR-021). A message is delivered twice only as often as <see cref="SagaSearch.Duplicates"/> allows.
/// </remarks>
public static class SagaExplorer
{
    private const string Saga = "the saga";

    public static async Task<SagaExploration> ExploreAsync<TSaga, TWorld>(
        SagaStateMachine<TSaga> machine,
        ISagaSurroundings<TWorld> surroundings,
        IReadOnlyList<SagaLossRule<TWorld>> rules,
        SagaSearch? search = null,
        IReadOnlyList<SagaDeliveryRule>? deliveryRules = null,
        CancellationToken ct = default)
        where TSaga : class, SagaStateMachineInstance
        where TWorld : notnull
    {
        search ??= new SagaSearch();
        SagaDriver<TSaga> driver = new(machine, search.Planted);
        Search<TSaga, TWorld> run = new(driver, surroundings, rules, deliveryRules ?? [], search);

        return await run.RunAsync(ct);
    }

    /// <summary>A message on its way, to one recipient; a repeat is one the saga has already taken.</summary>
    private sealed record InFlight(string Recipient, object Message, Guid? Token, string Content, bool IsRepeat = false)
    {
        public static InFlight To(string recipient, object message, Guid? token = null) =>
            new(recipient, message, token, JsonSerializer.Serialize(message, message.GetType()));

        public bool Equals(InFlight? other) =>
            other is not null &&
            Recipient == other.Recipient &&
            Token == other.Token &&
            IsRepeat == other.IsRepeat &&
            Message.GetType() == other.Message.GetType() &&
            Content == other.Content;

        public override int GetHashCode() => HashCode.Combine(Recipient, Message.GetType(), Content, IsRepeat);
    }

    /// <summary>All that decides what may happen next, each part its number in <see cref="Numbers{T}"/>.</summary>
    private readonly record struct Situation(int Instance, int World, Numbered Flying, Numbered Faulted, int Repeated);

    /// <summary>A bag of numbers, kept sorted so that two equal bags compare equal.</summary>
    private readonly struct Numbered(int[] items) : IEquatable<Numbered>
    {
        public int[] Items => items ?? [];

        public Numbered With(IEnumerable<int> added)
        {
            int[] next = [.. Items, .. added];
            Array.Sort(next);

            return new Numbered(next);
        }

        public Numbered Without(int item)
        {
            int at = Array.IndexOf(Items, item);

            return new Numbered([.. Items[..at], .. Items[(at + 1)..]]);
        }

        public bool Equals(Numbered other) => Items.AsSpan().SequenceEqual(other.Items);

        public override bool Equals(object? obj) => obj is Numbered other && Equals(other);

        public override int GetHashCode()
        {
            HashCode hash = new();
            foreach (int item in Items)
                hash.Add(item);

            return hash.ToHashCode();
        }
    }

    /// <summary>One number for each distinct value, so a situation is a few integers.</summary>
    private sealed class Numbers<T>
        where T : notnull
    {
        private readonly Dictionary<T, int> _numbers = [];

        private readonly List<T> _values = [];

        public T this[int number] => _values[number];

        public int Of(T value)
        {
            if (_numbers.TryGetValue(value, out int number))
                return number;

            _numbers.Add(value, _values.Count);
            _values.Add(value);

            return _values.Count - 1;
        }
    }

    private sealed record Visit(Situation Situation, int From, SagaStep? Step);

    /// <summary>A delivery to the saga, as every situation that makes it sees it.</summary>
    private sealed record Taken(int Instance, int[] Flying, Guid[] Cancelled, SagaStep Step, SagaTaking Taking);

    private sealed class Search<TSaga, TWorld>(
        SagaDriver<TSaga> driver,
        ISagaSurroundings<TWorld> surroundings,
        IReadOnlyList<SagaLossRule<TWorld>> rules,
        IReadOnlyList<SagaDeliveryRule> deliveryRules,
        SagaSearch bounds)
        where TSaga : class, SagaStateMachineInstance
        where TWorld : notnull
    {
        private readonly Numbers<string> _instances = new();

        private readonly Numbers<TWorld> _worlds = new();

        private readonly Numbers<InFlight> _messages = new();

        private readonly Dictionary<(int Instance, int Message), Taken> _taken = [];

        private readonly HashSet<Situation> _seen = [];

        private readonly List<Visit> _visits = [];

        private readonly Dictionary<string, SagaLoss> _losses = [];

        private readonly HashSet<string> _endings = [];

        private bool _isFull;

        private long _steps;

        public async Task<SagaExploration> RunAsync(CancellationToken ct)
        {
            // The empty text is no instance, which no JSON is.
            Reach(
                new Situation(
                    _instances.Of(""),
                    _worlds.Of(surroundings.Start),
                    new Numbered([]).With(Publish(surroundings.Opening)),
                    new Numbered([]),
                    0),
                -1,
                null);

            int next = 0;
            for (; next < _visits.Count && !_isFull; next++)
            {
                ct.ThrowIfCancellationRequested();
                await VisitAsync(next);
            }

            return new SagaExploration(!_isFull, _visits.Count, _steps, [.. _losses.Values], _endings);
        }

        private async Task VisitAsync(int at)
        {
            Situation situation = _visits[at].Situation;
            TWorld world = _worlds[situation.World];
            bool isAtRest = true;

            foreach (int message in situation.Flying.Items.Distinct())
            {
                if (_messages[message].Recipient == Saga)
                {
                    isAtRest = false;
                    Numbered rest = situation.Flying.Without(message);
                    await TakeAsync(situation with { Flying = rest }, message, at);

                    // A timer's token is spent once taken, so MassTransit discards its repeat as it does a stale one.
                    if (situation.Repeated < bounds.Duplicates &&
                        _messages[message] is { Token: null, IsRepeat: false } once &&
                        !ReferenceEquals(once.Message, surroundings.Opening))
                    {
                        await TakeAsync(
                            situation with
                            {
                                Flying = rest.With([_messages.Of(once with { IsRepeat = true })]),
                                Repeated = situation.Repeated + 1
                            },
                            message,
                            at);
                    }

                    continue;
                }

                InFlight sent = _messages[message];
                foreach (SagaReaction<TWorld> reaction in surroundings.Receive(world, sent.Recipient, sent.Message))
                {
                    isAtRest = false;
                    React(
                        situation with { Flying = situation.Flying.Without(message) },
                        reaction,
                        at,
                        new SagaStep(sent.Recipient, sent.Message, reaction.Description, false, []));
                }
            }

            if (isAtRest)
                Judge(situation, world, at);

            foreach (SagaReaction<TWorld> act in surroundings.Act(world))
                React(situation, act, at, new SagaStep("outside", null, act.Description, false, []));
        }

        private void React(Situation situation, SagaReaction<TWorld> reaction, int from, SagaStep step) =>
            Reach(
                situation with
                {
                    World = _worlds.Of(reaction.World),
                    Flying = situation.Flying.With(reaction.Published.SelectMany(Publish))
                },
                from,
                step);

        /// <summary>The saga takes a message that is no longer in <paramref name="situation"/>.</summary>
        private async Task TakeAsync(Situation situation, int message, int from)
        {
            if (!_taken.TryGetValue((situation.Instance, message), out Taken? taken))
            {
                taken = await DeliverAsync(situation.Instance, message);
                _taken.Add((situation.Instance, message), taken);
                JudgeDelivery(situation, taken, from);
            }

            Numbered flying = situation.Flying;
            foreach (int timer in flying.Items.Where(m => _messages[m].Token is { } t && taken.Cancelled.Contains(t)))
                flying = flying.Without(timer);

            Reach(
                situation with
                {
                    Instance = taken.Instance,
                    Flying = flying.With(taken.Flying),
                    Faulted = taken.Taking.Fault is not null ? situation.Faulted.With([message]) : situation.Faulted
                },
                from,
                taken.Step);
        }

        private async Task<Taken> DeliverAsync(int instance, int message)
        {
            InFlight arriving = _messages[message];
            string before = _instances[instance];
            SagaDelivery delivery = await driver.DeliverAsync(
                before.Length == 0 ? null : before,
                arriving.Message,
                arriving.Token);
            object[] sent = [.. delivery.Sent.Select(send => send.Message)];

            return new Taken(
                _instances.Of(delivery.Instance ?? ""),
                [
                    .. delivery.Sent.SelectMany(send =>
                        send.Queue is { } queue
                            ? [_messages.Of(InFlight.To(queue, send.Message))]
                            : Publish(send.Message)),
                    .. delivery.Armed.Select(timer => _messages.Of(InFlight.To(Saga, timer.Message, timer.Token)))
                ],
                [.. delivery.Cancelled],
                new SagaStep(
                    Saga,
                    arriving.Message,
                    arriving.IsRepeat
                        ? $"already taken once, {Outcome(before, delivery, sent)}"
                        : Outcome(before, delivery, sent),
                    true,
                    sent),
                new SagaTaking(arriving.Message, before.Length > 0, arriving.IsRepeat, delivery.Fault, sent));
        }

        private static string Outcome(string before, SagaDelivery delivery, object[] sent)
        {
            if (delivery.Fault is { } fault)
                return $"faults with {fault.GetType().Name}";

            string sends = sent.Length == 0
                ? "sends nothing"
                : $"sends {string.Join(", ", sent.Select(message => message.GetType().Name))}";

            return (before.Length == 0, delivery.Instance is null) switch
            {
                (true, true) => $"has no instance, {sends}",
                (false, true) => $"{sends} and ends",
                _ => sends
            };
        }

        private IEnumerable<int> Publish(object message)
        {
            IEnumerable<string> heard = surroundings.SubscribersTo(message);

            return (driver.Hears(message.GetType()) ? heard.Prepend(Saga) : heard)
                .Select(recipient => _messages.Of(InFlight.To(recipient, message)));
        }

        private void Reach(Situation situation, int from, SagaStep? step)
        {
            if (step is not null)
                _steps++;

            if (_seen.Contains(situation))
                return;

            if (_visits.Count >= bounds.MaximumSituations)
            {
                _isFull = true;

                return;
            }

            _seen.Add(situation);
            _visits.Add(new Visit(situation, from, step));
        }

        /// <summary>Once for each instance and message, at the first situation to deliver it, so by a shortest
        /// path.</summary>
        private void JudgeDelivery(Situation situation, Taken taken, int from)
        {
            foreach (SagaDeliveryRule rule in deliveryRules)
            {
                if (!_losses.ContainsKey(rule.Name) && rule.IsLoss(taken.Taking))
                {
                    _losses.Add(
                        rule.Name,
                        new SagaLoss(rule.Name, [.. PathTo(from), taken.Step], $"{_worlds[situation.World]}"));
                }
            }
        }

        private void Judge(Situation situation, TWorld world, int at)
        {
            SagaEnding<TWorld> ending = new(
                world,
                _instances[situation.Instance].Length > 0,
                [.. situation.Faulted.Items.Select(message => _messages[message].Message)],
                [.. situation.Flying.Items.Select(message => _messages[message].Message)]);

            _endings.Add($"{world}");

            foreach (SagaLossRule<TWorld> rule in rules)
            {
                if (!_losses.ContainsKey(rule.Name) && rule.IsLoss(ending))
                    _losses.Add(rule.Name, new SagaLoss(rule.Name, PathTo(at), $"{world}"));
            }
        }

        private List<SagaStep> PathTo(int at)
        {
            List<SagaStep> steps = [];
            for (Visit visit = _visits[at]; visit.Step is { } step; visit = _visits[visit.From])
                steps.Add(step);

            steps.Reverse();

            return steps;
        }
    }
}
