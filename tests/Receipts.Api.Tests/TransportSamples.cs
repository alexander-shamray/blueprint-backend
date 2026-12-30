using Common.Contracts.Payments.V1;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>The one event the transport's suites publish.</summary>
internal static class Samples
{
    public static PaymentCaptured Captured(Guid order) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = order,
            Reference = $"pay-{order}",
            Amount = 90m,
            Currency = "EUR",
            Channel = "card"
        };
}

internal static class Poll
{
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    /// <summary>Waits for a count to reach <paramref name="expected"/>, and fails on what it last was.</summary>
    public static async Task UntilAsync(Func<Task<int>> read, int expected)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Budget;
        int actual = await read();
        while (actual < expected && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            actual = await read();
        }

        actual.ShouldBe(expected);
    }
}
