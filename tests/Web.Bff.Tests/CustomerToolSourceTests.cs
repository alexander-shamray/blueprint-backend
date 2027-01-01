using Common.Assistant.Tools;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Assistant;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>The host's sources of tools as the core admits them, whichever services are left (ADR-151, ADR-454).
/// </summary>
public sealed class CustomerToolSourceTests(BffFactory factory) : IClassFixture<BffFactory>
{
    private CustomerToolSource[] Sources => [.. factory.Services.GetServices<CustomerToolSource>()];

    [Fact]
    public void Every_tool_is_one_the_read_only_policy_admits()
    {
        Sources.ShouldNotBeEmpty();
        Sources.ShouldAllBe(source => source.Tools.Count > 0);
        Sources
            .SelectMany(source => source.Tools)
            .ShouldAllBe(tool => ToolPolicy.ReadOnly.Refusal(tool) == null && tool.Side == ToolSide.Server);
    }

    [Fact]
    public async Task A_tool_a_source_does_not_hold_is_refused_by_each()
    {
        ToolContext context = new(new(Guid.CreateVersion7().ToString(), "customer"), "conversation", []);

        foreach (CustomerToolSource source in Sources)
        {
            (await source.InvokeAsync("no_such_tool", [], context, TestContext.Current.CancellationToken))
                .Content.ShouldBe("""{"error":"unknown_tool"}""");
        }
    }
}
