// Removed with: Ordering
using BffReplay;
using Common.Application;
using Common.Contracts;
using Common.Contracts.Ordering.V2;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>What the rebuild reads, each held to the code that owns it.</summary>
public sealed class ReplayTargetTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    private static readonly MessageTypeMap Contracts = new([typeof(IIntegrationEvent).Assembly]);

    // The BFF still replays a publisher whose service a fork removed (ADR-102), so the tree says which have a model.
    public static TheoryData<string> Publishers => [.. Publisher.All.Select(p => p.Name).Where(HasService)];

    [Fact]
    public void The_tool_replays_exactly_the_events_the_bff_registers_a_projection_consumer_for() =>
        ReplayedEvents.Types.ShouldBe(MessagingRegistrationTests.RegisteredProjectionEvents(), ignoreOrder: true);

    [Fact]
    public void Every_replayed_event_belongs_to_exactly_one_publisher()
    {
        foreach (Type replayed in ReplayedEvents.Types)
            Publisher.All.Count(p => ReplayedEvents.PublishedBy(p).Contains(replayed)).ShouldBe(1, replayed.Name);
    }

    // A tree every publisher was removed from has no row to read (ADR-446).
    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(Publishers))]
    public void Each_publisher_s_outbox_is_the_table_its_service_maps(string name)
    {
        Publisher publisher = Publisher.All.Single(p => p.Name == name);
        using DbContext context = Context(name);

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

    private static bool HasService(string name) =>
        Directory.Exists(
            Path.Combine(Path.GetDirectoryName(RepositoryFile.Locate("Platform.slnx"))!, "src", "Services", name));

    // The publisher's model as its service builds it, so the mapping is read where EF reads it and not as text. By
    // §4.1's names, so no service is named here; and with no connection string, as building the model opens nothing.
    private static DbContext Context(string name)
    {
        string assembly = $"{name}.Infrastructure";
        Type context = Type.GetType($"{assembly}.Persistence.{name}DbContext, {assembly}", throwOnError: true)!;
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(
            typeof(DbContextOptionsBuilder<>).MakeGenericType(context))!;

        return (DbContext)Activator.CreateInstance(context, builder.UseSqlServer().Options)!;
    }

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
