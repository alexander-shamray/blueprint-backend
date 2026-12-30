using MassTransit;
using MassTransit.Testing;
using Shouldly;

namespace Common.TestSupport;

/// <summary>Takes a sequence <see cref="SagaExplorer"/> found through MassTransit itself.</summary>
public static class SagaReplay
{
    /// <summary>Publishes what the saga took, each after the one before is consumed; returns what it sent.</summary>
    /// <remarks>
    /// An expiry is published by hand, so it is taken while its schedule is armed and dropped once it is not, as the
    /// scheduled one would be (ADR-021).
    /// </remarks>
    public static async Task<IReadOnlyList<object>> RunAsync(
        ITestHarness harness,
        IEnumerable<SagaStep> steps,
        CancellationToken ct)
    {
        SagaStep[] taken = [.. steps.Where(step => step.ToSaga)];

        foreach (SagaStep step in taken)
        {
            Guid id = NewId.NextGuid();
            await harness.Bus.Publish(step.Received!, context => context.MessageId = id, ct);
            (await harness.Consumed.Any(message => message.Context.MessageId == id, ct))
                .ShouldBeTrue($"{step.Received!.GetType().Name} was published and never consumed.");
        }

        // The harness records a scheduled message as sent; the sequence names what the saga itself sent.
        HashSet<Type> sent = [.. taken.SelectMany(step => step.Sent).Select(message => message.GetType())];

        return
        [
            .. harness
                .Sent
                .Select(message => sent.Contains(message.MessageType), new CancellationToken(canceled: true))
                .Select(message => message.MessageObject)
        ];
    }
}
