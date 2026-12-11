namespace Payments.Domain.Intents;

/// <summary>The reasons of Payments' own; every other decline carries the provider's code.</summary>
public static class DeclineReasons
{
    /// <summary>ADR-049's, and ADR-235's for an order cancelled while its payment was pending.</summary>
    public const string OrderCancelled = "order_cancelled";

    /// <summary>ADR-234's: the channel took the money in one step, which was returned at once.</summary>
    public const string OneStepUnsupported = "one_step_unsupported";

    /// <summary>ADR-241's: a channel reported a decline and gave no code of its own.</summary>
    public const string DeclinedByProvider = "declined_by_provider";

    /// <summary>ADR-271's: nothing was collected on delivery, and the report gave no code of its own.</summary>
    public const string RefusedOnDelivery = "refused_on_delivery";

    /// <summary>ADR-271's: less was collected on delivery than the order came to.</summary>
    public const string CollectedShort = "collected_short";

    /// <summary>ADR-322's: the order was amended to less than was captured, and the difference goes back.</summary>
    public const string OrderAmended = "order_amended";
}
