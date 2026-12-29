namespace Ordering.Infrastructure.Persistence;

/// <summary>Counts, in this replica, each customer's requests that wait for their lock.</summary>
/// <remarks>Each holds an open transaction and a pooled connection while it waits, so the count is what one
/// customer's waiting requests can take of the pool every other shares (ADR-430).</remarks>
internal sealed class CustomerLockQueue
{
    /// <summary>A judgement: room for a client that sends its cart's changes together, and a small part of a pool.
    /// </summary>
    internal const int MaxWaiting = 8;

    private readonly Lock _gate = new();

    private readonly Dictionary<Guid, int> _waiting = [];

    /// <summary>False where the queue is full, and then there is nothing to <see cref="Leave"/>.</summary>
    public bool TryEnter(Guid customer)
    {
        lock (_gate)
        {
            int waiting = _waiting.GetValueOrDefault(customer);
            if (waiting == MaxWaiting)
                return false;

            _waiting[customer] = waiting + 1;
            return true;
        }
    }

    public void Leave(Guid customer)
    {
        lock (_gate)
        {
            // The last one out takes the entry, or the map would keep every customer the replica ever served.
            if (--_waiting[customer] == 0)
                _waiting.Remove(customer);
        }
    }

    /// <summary>How many of the customer's requests wait now.</summary>
    internal int Waiting(Guid customer)
    {
        lock (_gate)
            return _waiting.GetValueOrDefault(customer);
    }

    /// <summary>How many customers it holds an entry for.</summary>
    internal int Customers
    {
        get
        {
            lock (_gate)
                return _waiting.Count;
        }
    }
}
