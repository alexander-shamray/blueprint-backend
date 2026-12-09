using MassTransit;
using Xunit;

namespace Common.TestSupport;

/// <summary>A test's start and stop of a bus, each of which ends by itself.</summary>
/// <remarks>
/// The broker refuses a declare outside an account's grant (ADR-036) and MassTransit retries it for ever, so a grant
/// too narrow would hang the run rather than fail the test.
/// </remarks>
public static class BoundedBus
{
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    /// <summary>Cancels the start at <paramref name="budget"/> and abandons it at twice that.</summary>
    /// <remarks>
    /// <see cref="IBusControl.StartAsync"/> stops a cancelled bus with no limit of its own, hence the second bound; it
    /// is the later one, so a start that does end at its token reports the broker's refusal.
    /// </remarks>
    public static async Task StartAsync(IBusControl bus, TimeSpan? budget = null)
    {
        TimeSpan limit = budget ?? Budget;
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(limit);

        await bus.StartAsync(bounded.Token).WaitAsync(limit * 2, ct);
    }

    /// <summary>Abandons the stop at <paramref name="budget"/> with a warning on the test.</summary>
    /// <remarks>
    /// A stop waits for a consumer whose publish the broker refuses (ADR-036). It warns rather than throws, since a
    /// throw from a <c>finally</c> would replace the test's own failure.
    /// </remarks>
    public static async Task StopAsync(IBusControl bus, TimeSpan? budget = null)
    {
        TimeSpan limit = budget ?? Budget;
        try
        {
            await bus.StopAsync(CancellationToken.None).WaitAsync(limit, CancellationToken.None);
        }
        catch (TimeoutException)
        {
            TestContext.Current.AddWarning($"The bus {bus.Address} did not stop within {limit} and was abandoned.");
        }
    }
}
