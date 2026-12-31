namespace Ordering.Application.Fulfilment;

/// <summary>What a fulfilment makes of one event: how it is answered, what it now holds, what is to be done.</summary>
public sealed record FulfilmentDecision(
    FulfilmentAnswer Answer,
    OrderFulfilment Order,
    IReadOnlyList<FulfilmentEffect> Effects);

public enum FulfilmentAnswer
{
    /// <summary>The stage has a branch for the event, though the branch may find nothing to do.</summary>
    Taken,

    /// <summary>Expected late or twice, and of no consequence here.</summary>
    Ignored,

    /// <summary>Nobody expects it here, so it is to fault rather than be lost (§9.6).</summary>
    Refused
}

/// <summary>One thing to do, in the order the decision lists them.</summary>
public abstract record FulfilmentEffect;

/// <summary>Sent and never published, so exactly one owning service executes it (§9.6).</summary>
public sealed record SendCommand(FulfilmentService To, object Command) : FulfilmentEffect;

/// <summary>Arms a timer in place of the one armed before it.</summary>
/// <param name="ArmedFor">Carried back by <see cref="TimerRanOut"/>, since a replaced timer still arrives
/// (ADR-021); null where the wait is held to no instant.</param>
public sealed record ArmTimer(FulfilmentTimer Timer, TimeSpan Delay, DateTimeOffset? ArmedFor = null)
    : FulfilmentEffect;

public sealed record DisarmTimer(FulfilmentTimer Timer) : FulfilmentEffect;

/// <summary>The fulfilment is over, and nothing of it is kept.</summary>
public sealed record Finish : FulfilmentEffect;

public enum FulfilmentService
{
    Inventory,
    Payments,

    /// <summary>This service itself, which the fulfilment too addresses by message only (§9.6).</summary>
    Ordering
}

/// <summary>One timer per wait (§9.6).</summary>
public enum FulfilmentTimer
{
    Stock,
    Payment,
    PaymentEnd,
    Price,
    Confirmation,
    Despatch,
    Release
}

/// <summary>A timer ran out, which is an event as any other.</summary>
public sealed record TimerRanOut(FulfilmentTimer Timer, DateTimeOffset? ArmedFor = null);

/// <summary>How long each wait lasts where the order itself does not say.</summary>
public sealed record FulfilmentDelays(
    TimeSpan Stock,
    TimeSpan Payment,
    TimeSpan PaymentEnd,
    TimeSpan Confirmation,
    TimeSpan Release,
    TimeSpan Despatch);
