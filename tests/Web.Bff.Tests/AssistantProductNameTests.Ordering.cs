// Removed with: Ordering
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Assistant.Providers;
using Shouldly;
using Web.Bff.Assistant;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>The same of a name on a line of an order, which the projection joins (ADR-151).</summary>
public sealed partial class AssistantProductNameTests
{
    // The fields as the model reads them in a tool result, spelled out rather than derived from a record's member.
    private const string ProductNameField = "productName";

    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_hostile_name_reaches_the_provider_inside_each_order_tool_s_result_and_nowhere_else()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Published(OrderEvents.Lamp, Hostile, At));
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));

        // The broker stays unreachable, so this host never takes the fixture's queue from under it.
        await using AssistantFactory factory = new() { DatabaseConnectionString = fixture.ConnectionString };
        IReadOnlyList<JsonElement> answers = await AnswersAsync(
            factory,
            new ToolCall("list", CustomerReadTools.ListOrders, []),
            new ToolCall("order", CustomerReadTools.GetOrder, new JsonObject { ["order_id"] = order.ToString() }));

        // The name sits in the field the instructions name, so renaming it in a tool's output fails here.
        answers[0].GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("lines")
            .EnumerateArray().ShouldHaveSingleItem().GetProperty(ProductNameField).GetString().ShouldBe(Hostile);
        answers[1].GetProperty("lines").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty(ProductNameField).GetString().ShouldBe(Hostile);
        AssistantRuntime.Instructions.ShouldContain($"`{ProductNameField}`");
    }
}
