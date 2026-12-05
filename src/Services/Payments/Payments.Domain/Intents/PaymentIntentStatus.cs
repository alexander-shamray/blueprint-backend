namespace Payments.Domain.Intents;

/// <summary>Where a <see cref="PaymentIntent"/> stands; every status but the first is final.</summary>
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
}
