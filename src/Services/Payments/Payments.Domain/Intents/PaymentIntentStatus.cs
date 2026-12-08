namespace Payments.Domain.Intents;

/// <summary>Where a <see cref="PaymentIntent"/> stands; a declined, cancelled or captured one never moves.</summary>
public enum PaymentIntentStatus
{
    /// <summary>Committed, with no verdict yet: the provider is being asked, or the customer is.</summary>
    Pending,
    Authorised,
    Declined,

    /// <summary>The order was cancelled while the payment was pending.</summary>
    Cancelled,

    /// <summary>Taken in one step and not returned, so no verdict is raised: a person settles it (ADR-246).</summary>
    Unreturned,

    /// <summary>The authorised money was taken, in whole or in part; only a refund follows (ADR-257).</summary>
    Captured,

    /// <summary>The order goes ahead with nothing held; its money is collected on delivery (ADR-270).</summary>
    OnDelivery,
}
