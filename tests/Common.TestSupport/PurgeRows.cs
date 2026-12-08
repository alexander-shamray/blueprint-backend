using Common.Application;
using Common.Domain;
using Common.Infrastructure.Outbox;

namespace Common.TestSupport;

/// <summary>What the shared purge suites stage, outside their classes so that the event is not generic.</summary>
public static class PurgeRows
{
    public const string Endpoint = "probe-events";

    // The suites' own map and format: a purge reads neither the type nor the payload, so no service's is needed.
    private static readonly MessageTypeMap Types = new([typeof(PurgeRows).Assembly]);
    private static readonly OutboxJson Json = new([]);

    // Far from the window on either side, so each test is about the predicate, not a boundary.
    public static DateTimeOffset LongAgo => DateTimeOffset.UtcNow.AddDays(-30);
    public static DateTimeOffset Recently => DateTimeOffset.UtcNow.AddDays(-1);

    /// <summary>A key in §8.5's shape, distinct per call, because the column is the primary key.</summary>
    public static string Key() =>
        $"{Guid.CreateVersion7()}:tests.purge:{Guid.CreateVersion7()}";

    /// <summary>An unprocessed outbox row that occurred at <paramref name="occurredAt"/>.</summary>
    public static OutboxMessage OutboxRow(DateTimeOffset occurredAt) =>
        OutboxMessage.Stage(new ProbeEvent(occurredAt), OutboxLane.Local, Guid.CreateVersion7(), Types, Json);

    private sealed record ProbeEvent(DateTimeOffset OccurredAt) : IDomainEvent;
}
