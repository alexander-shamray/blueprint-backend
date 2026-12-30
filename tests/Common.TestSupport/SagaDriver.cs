using System.Reflection;
using System.Text.Json;
using MassTransit;
using MassTransit.Middleware;

namespace Common.TestSupport;

/// <summary>Delivers one message at a time to a real state machine, with no bus and no repository.</summary>
/// <remarks>
/// The machine's own correlation and missing-instance policy run, as <see cref="ISagaPolicy{TSaga,TMessage}"/> has
/// them, and a fault leaves the instance and the bus as they were, as the saga's outbox does (ADR-032).
/// </remarks>
internal sealed class SagaDriver<TSaga>
    where TSaga : class, SagaStateMachineInstance
{
    private static readonly MethodInfo DeliverMethod =
        typeof(SagaDriver<TSaga>).GetMethod(nameof(DeliverTypedAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly Dictionary<Type, Func<string?, object, Guid?, Task<SagaDelivery>>> _deliveries;

    private readonly SagaStateMachine<TSaga> _machine;

    private readonly SagaFaults _planted;

    private readonly PropertyInfo[] _unrecorded;

    private readonly Dictionary<SagaBranch, Func<TSaga, bool>> _isIn;

    public SagaDriver(SagaStateMachine<TSaga> machine, SagaFaults planted)
    {
        // An instance is copied as JSON, which leaves such a property behind without a word.
        string[] uncopied =
        [
            .. typeof(TSaga)
                .GetProperties()
                .Where(property => property.GetSetMethod() is null || property.GetIndexParameters().Length > 0)
                .Select(property => property.Name)
        ];

        if (uncopied.Length > 0)
        {
            throw new ArgumentException(
                $"{typeof(TSaga).Name} has no public setter for {string.Join(", ", uncopied)}, so no copy keeps it.",
                nameof(machine));
        }

        _machine = machine;
        _planted = planted;
        _unrecorded =
        [
            .. planted.Unrecorded.Select(name =>
                typeof(TSaga).GetProperty(name) ??
                throw new ArgumentException($"{typeof(TSaga).Name} has no {name}.", nameof(planted)))
        ];
        _isIn = planted
            .Unhandled
            .Concat(planted.Ignored)
            .Distinct()
            .ToDictionary(
                branch => branch,
                branch => machine.Accessor.GetStateExpression(machine.GetState(branch.State)).Compile());
        _deliveries = machine
            .Correlations
            .GroupBy(correlation => correlation.DataType)
            .ToDictionary(byType => byType.Key, byType => Delivery(byType.Last()));

        // A fault in a message the saga does not hear would plant nothing, and a search would pass for it.
        string[] unheard =
        [
            .. _isIn
                .Keys
                .Select(branch => branch.Message)
                .Concat(planted.DiscardedWithNoInstance)
                .Where(message => !Hears(message))
                .Select(message => $"{message}")
        ];

        if (unheard.Length > 0)
        {
            throw new ArgumentException(
                $"{typeof(TSaga).Name} does not hear {string.Join(", ", unheard)}.",
                nameof(planted));
        }
    }

    public bool Hears(Type message) => _deliveries.ContainsKey(message);

    /// <summary>Delivers to an instance as <see cref="SagaDelivery.Instance"/> left it, or to none.</summary>
    public Task<SagaDelivery> DeliverAsync(string? instance, object message, Guid? token) =>
        _deliveries[message.GetType()](instance, message, token);

    private Func<string?, object, Guid?, Task<SagaDelivery>> Delivery(EventCorrelation correlation)
    {
        Func<EventCorrelation, string?, object, Guid?, Task<SagaDelivery>> deliver = DeliverMethod
            .MakeGenericMethod(correlation.DataType)
            .CreateDelegate<Func<EventCorrelation, string?, object, Guid?, Task<SagaDelivery>>>(this);

        return (instance, message, token) => deliver(correlation, instance, message, token);
    }

    private async Task<SagaDelivery> DeliverTypedAsync<T>(
        EventCorrelation untyped,
        string? instance,
        object message,
        Guid? token)
        where T : class
    {
        var correlation = (EventCorrelation<TSaga, T>)untyped;
        SagaDeliveryLog log = new(instance);
        MassTransit.Context.MessageConsumeContext<T> received =
            new(new SagaDeliveryContext(message, token, log), (T)message);
        TSaga? saga = instance is null ? null : JsonSerializer.Deserialize<TSaga>(instance);
        string? after = instance;
        IPipe<ConsumeContext<T>> repository =
            Pipe.ExecuteAsync<ConsumeContext<T>>(async context =>
                after = await ConsumeAsync(correlation, context, saga));

        try
        {
            if (correlation.MessageFilter is { } filter)
                await filter.Send(received, repository);
            else
                await repository.Send(received);
        }
        // What this driver cannot do is no fault of the saga's, and would pass for a loss somebody was told of.
        catch (Exception fault) when (fault.GetBaseException() is not NotSupportedException)
        {
            return new SagaDelivery(instance, [], [], [], fault);
        }

        return new SagaDelivery(after, log.Sent, log.Armed, log.Cancelled, null);
    }

    private async Task<string?> ConsumeAsync<T>(
        EventCorrelation<TSaga, T> correlation,
        ConsumeContext<T> context,
        TSaga? saga)
        where T : class
    {
        SagaConsumeContext<TSaga, T>? consumed = null;
        IPipe<SagaConsumeContext<TSaga, T>> machine =
            Pipe.ExecuteAsync<SagaConsumeContext<TSaga, T>>(async sagaContext =>
            {
                consumed = sagaContext;
                await new StateMachineSagaMessageFilter<TSaga, T>(_machine, correlation.Event)
                    .Send(sagaContext, Pipe.Empty<SagaConsumeContext<TSaga, T>>());
            });

        // A message for another instance finds none, as the repository's load by id would.
        TSaga? found = context.CorrelationId is { } id && id != saga?.CorrelationId ? null : saga;

        if (found is null && correlation.Policy.PreInsertInstance(context, out TSaga? inserted))
            found = inserted;

        if (found is not null && PlantedIn(_planted.Unhandled, typeof(T), found) is { } removed)
            throw new UnhandledEventException(_machine.Name, correlation.Event.Name, removed.State);

        if (found is not null && PlantedIn(_planted.Ignored, typeof(T), found) is not null)
            return JsonSerializer.Serialize(found);

        if (found is not null)
        {
            await correlation.Policy.Existing(
                new MassTransit.Context.DefaultSagaConsumeContext<TSaga, T>(context, found),
                machine);
        }
        else if (!_planted.DiscardedWithNoInstance.Contains(typeof(T)))
        {
            await correlation.Policy.Missing(context, machine);
        }

        if (consumed is null)
            return saga is null ? null : JsonSerializer.Serialize(saga);

        if (saga is not null && found is null)
            throw new NotSupportedException($"{typeof(T).Name} started a second instance; a search drives one.");

        if (_unrecorded.Length > 0)
        {
            TSaga untouched = Activator.CreateInstance<TSaga>();
            foreach (PropertyInfo property in _unrecorded)
                property.SetValue(consumed.Saga, property.GetValue(untouched));
        }

        return consumed.IsCompleted ? null : JsonSerializer.Serialize(consumed.Saga);
    }

    private SagaBranch? PlantedIn(IEnumerable<SagaBranch> branches, Type message, TSaga saga) =>
        branches.FirstOrDefault(branch => branch.Message == message && _isIn[branch](saga));
}

/// <summary>What one delivery did; <c>Instance</c> is null where the saga holds none after it.</summary>
internal sealed record SagaDelivery(
    string? Instance,
    IReadOnlyList<SagaSend> Sent,
    IReadOnlyList<SagaTimer> Armed,
    IReadOnlyList<Guid> Cancelled,
    Exception? Fault);

/// <summary>A message the saga sent to a queue, or published where <c>Queue</c> is null.</summary>
internal sealed record SagaSend(string? Queue, object Message);

internal sealed record SagaTimer(Guid Token, object Message);
