namespace Ordering.Application.Privacy;

/// <summary>A customer's lock was not taken: held past the wait, the wait ended as a deadlock victim, or too many of
/// their requests waited for it already.</summary>
/// <remarks>An exception, not an <c>Error</c>: no rule decided anything, and a consumer's retry must see a fault.
/// Ordering.Api answers it 503, or 429 for the last, with <c>Retry-After</c> (§10.5, ADR-430).</remarks>
public sealed class CustomerLockNotTakenException : Exception
{
    public CustomerLockNotTakenException(string resource, Exception inner)
        : base($"The customer lock {resource} was not taken in time.", inner)
    {
    }

    private CustomerLockNotTakenException(string message)
        : base(message) =>
        QueueFull = true;

    /// <summary>The lock was not asked for, as the customer's own requests fill the queue for it (ADR-430).</summary>
    public bool QueueFull { get; }

    public static CustomerLockNotTakenException ForFullQueue(string resource) =>
        new($"The customer lock {resource} was not asked for: too many requests of theirs wait for it.");
}
