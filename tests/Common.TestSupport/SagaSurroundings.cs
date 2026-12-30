namespace Common.TestSupport;

/// <summary>What surrounds one saga instance: the services it commands and hears, as small as a test needs.</summary>
/// <typeparam name="TWorld">What those services hold; an immutable type with value equality.</typeparam>
/// <remarks><see cref="SagaExplorer"/> compares messages by type and content, so build each event once.</remarks>
public interface ISagaSurroundings<TWorld>
    where TWorld : notnull
{
    TWorld Start { get; }

    /// <summary>The event that starts the saga.</summary>
    object Opening { get; }

    /// <summary>Who hears a published event beside the saga, each on a queue of its own.</summary>
    IEnumerable<string> SubscribersTo(object message);

    /// <summary>Every way a recipient may answer; none where it cannot take the message yet and it waits.</summary>
    IEnumerable<SagaReaction<TWorld>> Receive(TWorld world, string recipient, object message);

    /// <summary>What a person or a clock outside the saga may do now, or may never do.</summary>
    IEnumerable<SagaReaction<TWorld>> Act(TWorld world);
}

/// <summary>One thing that may happen: what it leaves behind and the events it publishes.</summary>
public sealed record SagaReaction<TWorld>(string Description, TWorld World, params object[] Published);

/// <summary>A rest: no message is left that anybody can take.</summary>
/// <param name="World">What the surroundings hold.</param>
/// <param name="HasInstance">Whether the saga still waits, with no timer left to end the wait.</param>
/// <param name="Faulted">The deliveries the saga refused, which an operator finds in the error queue.</param>
/// <param name="Stuck">The messages whose recipient never came to be able to take them.</param>
public sealed record SagaEnding<TWorld>(
    TWorld World,
    bool HasInstance,
    IReadOnlyList<object> Faulted,
    IReadOnlyList<object> Stuck);

/// <summary>An ending that is never acceptable.</summary>
public sealed record SagaLossRule<TWorld>(string Name, Func<SagaEnding<TWorld>, bool> IsLoss);

/// <summary>One delivery to the saga, as a rule sees it.</summary>
/// <param name="HadInstance">Whether the message found an instance.</param>
/// <param name="IsRepeat">Whether the saga had taken this message once already.</param>
/// <param name="Fault">What the saga refused it with; null where it took it.</param>
/// <param name="Sent">What the saga sent or published, in order.</param>
public sealed record SagaTaking(
    object Message,
    bool HadInstance,
    bool IsRepeat,
    Exception? Fault,
    IReadOnlyList<object> Sent);

/// <summary>A delivery that is never acceptable, whatever follows it: no <see cref="SagaEnding{TWorld}"/> shows a
/// message the saga dropped.</summary>
public sealed record SagaDeliveryRule(string Name, Func<SagaTaking, bool> IsLoss);

/// <summary>The bounds of a search, and the faults put into the saga for it.</summary>
public sealed record SagaSearch
{
    /// <summary>A search that reaches it stops, and says it is incomplete.</summary>
    public int MaximumSituations { get; init; } = 500_000;

    /// <summary>How many messages in one sequence the saga may take a second time, at any moment after the
    /// first.</summary>
    /// <remarks>Never the opening, whose repeat would start a second saga; the inbox is what drops it (§9.5).</remarks>
    public int Duplicates { get; init; }

    public SagaFaults Planted { get; init; } = new();
}

/// <summary>Faults put into a saga, to prove a search finds the loss the saga's own code prevents.</summary>
public sealed record SagaFaults
{
    /// <summary>Events whose <c>OnMissingInstance</c> is taken away.</summary>
    public IReadOnlyCollection<Type> DiscardedWithNoInstance { get; init; } = [];

    /// <summary>Branches taken away, so the event faults in that state.</summary>
    public IReadOnlyCollection<SagaBranch> Unhandled { get; init; } = [];

    /// <summary>Branches replaced by an <c>Ignore</c>.</summary>
    public IReadOnlyCollection<SagaBranch> Ignored { get; init; } = [];

    /// <summary>Properties of the instance no transition records.</summary>
    public IReadOnlyCollection<string> Unrecorded { get; init; } = [];
}

/// <summary>What a saga does with one message in one state.</summary>
public sealed record SagaBranch(string State, Type Message);
