using Common.Infrastructure.Inbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Shouldly;
using Web.Bff.Persistence;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-051's schema as the design-time model holds it, which builds with no server to reach.</summary>
public sealed partial class ProjectionModelTests
{
    static partial void AddOrderTables(List<string> tables);

    [Fact]
    public void Every_table_is_in_the_bff_schema()
    {
        using BffDbContext db = Context();
        IModel model = db.GetService<IDesignTimeModel>().Model;

        string[] tables = [.. model.GetEntityTypes().Select(e => $"{e.GetSchema()}.{e.GetTableName()}")];

        List<string> expected = ["bff.InboxMessages", "bff.PersonalDataErasures", "bff.SavedAddresses"];
        AddOrderTables(expected);

        tables.ShouldBe(expected, ignoreOrder: true);
    }

    [Fact]
    public void The_snapshot_holds_the_model_and_nothing_else()
    {
        using BffDbContext db = Context();

        // Else the next migration would carry a change nobody made, such as the drop of a table that has gone.
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [Fact]
    public void The_inbox_is_keyed_on_message_and_endpoint()
    {
        using BffDbContext db = Context();
        IEntityType inbox = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(InboxMessage))!;

        inbox.FindPrimaryKey()!.Properties.Select(p => p.Name).ShouldBe(
            [nameof(InboxMessage.MessageId), nameof(InboxMessage.Endpoint)]);
    }

    // The provider is named so the model is SQL Server's; nothing connects to build it.
    private static BffDbContext Context() =>
        new(new DbContextOptionsBuilder<BffDbContext>().UseSqlServer("Server=model-only.invalid").Options);
}
