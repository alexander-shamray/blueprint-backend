using MassTransit;
using MassTransit.Testing;
using Shouldly;

namespace Common.TestSupport;

/// <summary>Takes a sequence <see cref="SagaExplorer"/> found through MassTransit itself.</summary>
public static class SagaReplay
{
    /// <summary>Publishes what the saga took, each after the one before is consumed; returns all it sent to a
    /// queue, which is more than the sequence says where the two disagree.</summary>
    public static async Task<IReadOnlyList<object>> RunAsync(
        ITestHarness harness,
        IEnumerable<SagaStep> steps,
        CancellationToken ct)
    {
        foreach (SagaStep step in steps.Where(step => step.ToSaga))
        {
            Guid id = NewId.NextGuid();
            await harness.Bus.Publish(step.Received!, context => context.MessageId = id, ct);
            (await harness.Consumed.Any(message => message.Context.MessageId == id, ct))
                .ShouldBeTrue($"{step.Received!.GetType().Name} was published and never consumed.");
        }

        // The harness records an armed timer as sent, and only that has a delay.
        return
        [
            .. harness
                .Sent
                .Select(message => message.Context.Delay is null, new CancellationToken(canceled: true))
                .Select(message => message.MessageObject)
        ];
    }
}
