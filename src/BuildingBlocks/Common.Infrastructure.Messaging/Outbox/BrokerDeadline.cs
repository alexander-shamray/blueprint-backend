namespace Common.Infrastructure.Outbox;

/// <summary>The bound on every send an outbox row makes to the broker, in either lane (§9.4).</summary>
/// <remarks>A <c>Local</c> handler that sends goes through this too, or a block holds its lane (§9.4).</remarks>
public static class BrokerDeadline
{
    /// <summary>How long one send may take: well inside <see cref="OutboxDispatcher.LeaseSeconds"/>, so a blocked
    /// pass still holds its rows' lease when it hands them back.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // Ambient, so a send inside a projection handler meets the pass's block with no pass handed to handlers.
    private static readonly AsyncLocal<BrokerBlock?> Pass = new();

    /// <summary>Makes <paramref name="block"/> the one every send of the calling pass reads and raises.</summary>
    internal static void Watch(BrokerBlock block) => Pass.Value = block;

    /// <summary>Runs one send, or throws <see cref="BrokerBlockedException"/> at the limit, and at once where the
    /// pass has already met it.</summary>
    public static async Task SendAsync(Func<CancellationToken, Task> send, TimeProvider clock, CancellationToken ct)
    {
        if (Pass.Value is { Raised: true })
            throw new BrokerBlockedException();

        using CancellationTokenSource deadline = new(Limit, clock);
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);

        try
        {
            // Waited on as well as cancelled, as a send may not read its token while the broker holds it.
            await send(either.Token).WaitAsync(either.Token);
        }
        catch (Exception ex) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            Pass.Value?.Raise();
            throw new BrokerBlockedException(ex);
        }
    }
}
