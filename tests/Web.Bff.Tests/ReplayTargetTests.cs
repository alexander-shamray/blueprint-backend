using BffReplay;
using Catalog.Infrastructure.Persistence;
using Common.Application;
using Common.Contracts;
using Common.Contracts.Ordering.V2;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Ordering.Infrastructure.Persistence;
using Payments.Infrastructure.Persistence;
using Receipts.Infrastructure.Persistence;
using Shipping.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>What the rebuild reads, each held to the code that owns it.</summary>
public sealed class ReplayTargetTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    private static readonly MessageTypeMap Contracts = new([typeof(IIntegrationEvent).Assembly]);

    public static TheoryData<string> Publishers => [.. Publisher.All.Select(p => p.Name)];

    // Each publisher's model as its service builds it, so the mapping is read where EF reads it, not as text.
    private static readonly Dictionary<string, Func<DbContext>> Models = new()
    {
        ["Catalog"] = () => new CatalogDbContext(Options<CatalogDbContext>()),
        ["Ordering"] = () => new OrderingDbContext(Options<OrderingDbContext>()),
        ["Payments"] = () => new PaymentsDbContext(Options<PaymentsDbContext>()),
        ["Shipping"] = () => new ShippingDbContext(Options<ShippingDbContext>()),
        ["Receipts"] = () => new ReceiptsDbContext(Options<ReceiptsDbContext>())
    };

    [Fact]
    public void The_tool_replays_exactly_the_events_the_bff_registers_a_projection_consumer_for() =>
        ReplayedEvents.Types.ShouldBe(MessagingRegistrationTests.RegisteredProjectionEvents(), ignoreOrder: true);

    [Fact]
    public void Every_replayed_event_belongs_to_exactly_one_publisher()
    {
        foreach (Type replayed in ReplayedEvents.Types)
            Publisher.All.Count(p => ReplayedEvents.PublishedBy(p).Contains(replayed)).ShouldBe(1, replayed.Name);
    }

    [Theory]
    [MemberData(nameof(Publishers))]
    public void Each_publisher_s_outbox_is_the_table_its_service_maps(string name)
    {
        Publisher publisher = Publisher.All.Single(p => p.Name == name);
        using DbContext context = Models[name]();

        IEntityType outbox = context.Model.FindEntityType(typeof(OutboxMessage)).ShouldNotBeNull(name);
        outbox.GetTableName().ShouldBe("OutboxMessages", name);
        outbox.GetSchema().ShouldBe(publisher.Schema, name);
    }

    [Fact]
    public void A_staged_event_reads_back_as_the_event_its_publisher_wrote()
    {
        OrderPlaced placed = OrderEvents.Placed(Guid.CreateVersion7(), Guid.CreateVersion7(), At);
        OutboxRow row = Row(placed, placed.MessageId);

        IIntegrationEvent read = ReplayPayload.Read(row, Contracts, new OutboxJson([]));

        OrderPlaced back = read.ShouldBeOfType<OrderPlaced>();
        back.MessageId.ShouldBe(placed.MessageId);
        back.OccurredAt.ShouldBe(placed.OccurredAt);
        back.Lines.ShouldBe(placed.Lines);
    }

    [Fact]
    public void A_row_whose_payload_names_another_message_stops_the_replay()
    {
        OrderPlaced placed = OrderEvents.Placed(Guid.CreateVersion7(), Guid.CreateVersion7(), At);
        OutboxRow row = Row(placed, Guid.CreateVersion7());

        InvalidOperationException refused = Should.Throw<InvalidOperationException>(
            () => ReplayPayload.Read(row, Contracts, new OutboxJson([])));

        refused.Message.ShouldContain("sends the row's own message or nothing");
    }

    // No connection string: building the model opens nothing.
    private static DbContextOptions<T> Options<T>()
        where T : DbContext =>
        new DbContextOptionsBuilder<T>().UseSqlServer().Options;

    // Staged through the publishers' own path, so the payload is the bytes a service writes (§9.4).
    private static OutboxRow Row(OrderPlaced message, Guid rowMessageId)
    {
        OutboxMessage staged = OutboxMessage.Stage(
            message,
            OutboxLane.Broker,
            message.CorrelationId,
            Contracts,
            new OutboxJson([]));

        return new OutboxRow(
            1,
            rowMessageId,
            staged.CorrelationId,
            staged.MessageType,
            staged.Payload,
            staged.OccurredAt);
    }
}
