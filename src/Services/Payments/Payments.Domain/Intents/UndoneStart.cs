namespace Payments.Domain.Intents;

/// <summary>How what a provider's answer to Start held was given back, once its payment was no longer wanted.</summary>
public enum UndoneStart
{
    /// <summary>The hold was released, so a report of the hold is old and one of money is new (ADR-245).</summary>
    Voided,

    /// <summary>The money taken in one step was refunded whole, so a report of the hold or the money is old.</summary>
    Refunded
}
