namespace Payments.Domain.Intents;

/// <summary>The reasons of Payments' own; every other decline carries the provider's code.</summary>
public static class DeclineReasons
{
    /// <summary>ADR-049's.</summary>
    public const string OrderCancelled = "order_cancelled";

    /// <summary>ADR-233's: the channel wanted the customer to act, which an intent cannot yet wait for.</summary>
    public const string ActionUnsupported = "action_unsupported";
}
