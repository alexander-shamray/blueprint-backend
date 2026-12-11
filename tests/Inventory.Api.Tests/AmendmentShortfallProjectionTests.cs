using System.Diagnostics.Metrics;
using Common.Application;
using Common.Infrastructure.Outbox;
using Inventory.Domain.Reservations;
using Inventory.Domain.Reservations.Events;
using Inventory.TestSupport;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>§13.3: the projection flipping each shortfall's <c>Counted</c> counts a twice-delivered row once.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class AmendmentShortfallProjectionTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Two_deliveries_count_each_short_line_of_the_revision_once_and_no_other_revisions()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO inventory.Reservations (OrderId, Status, UnavailableProductIds, CreatedAt, UpdatedAt, Revision)
            VALUES ({0}, 'Reserved', '[]', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 2);

            INSERT INTO inventory.ReservationShortfalls (OrderId, Revision, ProductId, Quantity)
            VALUES
                ({0}, 2, NEWID(), 0.5),
                ({0}, 2, NEWID(), 1.25),
                ({0}, 1, NEWID(), 0.1);
            """,
            order);
        AmendmentShortfallDomainEvent raised = new(new OrderId(order), 2, DateTimeOffset.UtcNow);
        await fixture.StageOutboxAsync(
            OutboxMessage.Stage(raised, OutboxLane.Local, order, fixture.MessageTypes, fixture.OutboxJson),
            OutboxMessage.Stage(raised, OutboxLane.Local, order, fixture.MessageTypes, fixture.OutboxJson));
        long observed = 0;
        using MeterListener listener = new()
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "Inventory.Reservations" &&
                    instrument.Name == "inventory.amendment.shortfall")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref observed, value));
        listener.Start();

        await fixture.ProcessOutboxBatchAsync();

        Interlocked
            .Read(ref observed)
            .ShouldBe(2, "§13.3: a counter is a claim against the row, fired once per fact");
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM inventory.ReservationShortfalls
                WHERE OrderId = {0}
                    AND Counted = 0
                """,
                order))
            .ShouldBe(1, "revision 1's line is its own event's to claim");
    }
}
