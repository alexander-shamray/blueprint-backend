using System.Net;
using System.Net.Http.Json;
using System.Text;
using Common.Assistant.Protocol;
using Shouldly;
using Web.Bff.Assistant;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>What the host retains for a conversation that was opened and never used (ADR-395).</summary>
[Collection(nameof(AssistantHeldMemoryCollection))]
public sealed class AssistantHeldMemoryTests
{
    // The process's own heap drifts by megabytes, which this many share out below the bound.
    private const int Customers = 32;

    // Far under what the same tools hold as parsed nodes, with room for the event ring and the session.
    private const long MostPerConversation = 128 * 1024;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The elements that cost the most nodes a character.
    [Theory]
    [InlineData("""{"":0}""")]
    [InlineData("{}")]
    [InlineData("0")]
    public async Task The_largest_client_tools_and_host_options_are_held_as_little_more_than_their_text(string filler)
    {
        int perCustomer = new AssistantOptions().MaxConversations;
        string opening = Opening(filler);
        await using AssistantFactory factory = new();
        List<string> ids = [];

        // The first open pays for the pipeline and the serialiser, which are not the conversation's.
        await OpenAsync(factory, Guid.CreateVersion7(), opening);
        long before = await SettledHeapAsync();

        for (int i = 0; i < Customers; i++)
        {
            Guid customer = Guid.CreateVersion7();

            for (int j = 0; j < perCustomer; j++)
                ids.Add(await OpenAsync(factory, customer, opening));
        }

        long held = GC.GetTotalMemory(forceFullCollection: true) - before;

        ids.Distinct().Count().ShouldBe(Customers * perCustomer);
        (held / ids.Count).ShouldBeLessThan(MostPerConversation);
    }

    // An earlier test's host let go between the two readings would hide what the conversations hold, and work it
    // left unwinding can hold one for seconds after its dispose.
    private static async Task<long> SettledHeapAsync()
    {
        const long Drift = 1024 * 1024;
        long lowest = GC.GetTotalMemory(forceFullCollection: true);
        long fell = TimeProvider.System.GetTimestamp();

        while (TimeProvider.System.GetElapsedTime(fell) < TimeSpan.FromSeconds(6))
        {
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            long now = GC.GetTotalMemory(forceFullCollection: true);

            if (lowest - now > Drift)
                fell = TimeProvider.System.GetTimestamp();

            lowest = Math.Min(lowest, now);
        }

        return lowest;
    }

    private static async Task<string> OpenAsync(AssistantFactory factory, Guid customer, string opening)
    {
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, customer.ToString());
        using StringContent body = new(opening, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync("/v1/assistant/conversations", body, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));

        return (await response.Content.ReadFromJsonAsync<ConversationOpened>(Ct)).ShouldNotBeNull().Id;
    }

    private static string Opening(string filler)
    {
        const int Tools = 8;
        const string Annotations =
            """{"readOnlyHint":true,"destructiveHint":false,"idempotentHint":true,"openWorldHint":false}""";
        // Each schema leaves room in the total for its tool's name, title and description.
        string schema = Filled(filler, AssistantEndpoints.MaxClientToolsLength / Tools - 32);
        IEnumerable<string> tools = Enumerable.Range(0, Tools).Select(i =>
            $$"""
            {"name":"open_page_{{i}}","title":"Open","description":"Opens.","inputSchema":{{schema}},
             "annotations":{{Annotations}}}
            """);

        return $$"""
            {"client":{"name":"web","version":"1.0.0"},"locale":"en-GB","catalogue":[],
             "clientTools":[{{string.Join(',', tools)}}],
             "hostOptions":{{Filled(filler, AssistantEndpoints.MaxObjectLength)}}}
            """;
    }

    private static string Filled(string filler, int length)
    {
        int count = (length - """{"a":[]}""".Length + 1) / (filler.Length + 1);

        return $$"""{"a":[{{string.Join(',', Enumerable.Repeat(filler, count))}}]}""";
    }
}

/// <summary>Runs alone, since the heap it measures is the whole process's.</summary>
[CollectionDefinition(nameof(AssistantHeldMemoryCollection), DisableParallelization = true)]
public sealed class AssistantHeldMemoryCollection;
