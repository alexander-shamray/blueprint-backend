// Removed with: Catalog
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Assistant.Providers;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Assistant;
using Web.Bff.TestSupport;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>The same of a name that Catalog answers (ADR-151).</summary>
public sealed partial class AssistantProductNameTests
{
    private const string NameField = "name";

    [Fact]
    public async Task A_hostile_name_reaches_the_provider_inside_each_product_tool_s_result_and_nowhere_else()
    {
        await using StubCatalog catalog = new();
        await catalog.InitializeAsync();
        catalog.Prices[OrderEvents.Lamp] = (Hostile, 19.99m, OrderEvents.Currency);

        await using AssistantFactory factory = new() { PricingAddress = catalog.Address };
        IReadOnlyList<JsonElement> answers = await AnswersAsync(
            factory,
            new ToolCall(
                "product",
                ProductTools.GetProduct,
                new JsonObject { ["product_id"] = OrderEvents.Lamp.ToString(), ["currency"] = OrderEvents.Currency }),
            new ToolCall(
                "search",
                ProductTools.SearchProducts,
                new JsonObject { ["query"] = "Lamp", ["currency"] = OrderEvents.Currency }),
            new ToolCall(
                "propose",
                ProductTools.ProposeCart,
                new JsonObject
                {
                    ["currency"] = OrderEvents.Currency,
                    ["lines"] = new JsonArray(
                        new JsonObject { ["product_id"] = OrderEvents.Lamp.ToString(), ["quantity"] = 1m })
                }));

        // The name sits in the field the guidance names, so renaming it in a tool's output fails here.
        answers[0].GetProperty(NameField).GetString().ShouldBe(Hostile);
        answers[1].GetProperty("products").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty(NameField).GetString().ShouldBe(Hostile);
        answers[2].GetProperty("lines").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty(NameField).GetString().ShouldBe(Hostile);
        factory.Services.GetRequiredService<ProductTools>().Guidance.ReplaceLineEndings(" ").ShouldContain(
            $"`{NameField}` in what {ProductTools.GetProduct}, {ProductTools.SearchProducts} and " +
            $"{ProductTools.ProposeCart} return");
    }
}
