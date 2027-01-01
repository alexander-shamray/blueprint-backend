// Removed with: Ordering
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Assistant;
using Common.Assistant.Protocol;
using Common.Assistant.Providers;
using Common.Assistant.Tools;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Assistant;
using Web.Bff.TestSupport;
using Xunit;

namespace Web.Bff.Tests;

/// <summary><c>list_regular_purchases</c> over a real gRPC server, under the token its turn began with (ADR-365).
/// </summary>
public sealed class CustomerRegularPurchasesToolTests : IAsyncLifetime
{
    private const string CallerHeader = "Bearer the-customers-own";

    private const string OrderingUnavailable = """{"error":"ordering_unavailable"}""";

    private readonly StubOrdering _ordering = new();

    private AssistantFactory _factory = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Interactions => [.. RegularPurchasesContract.Descriptions];

    public async ValueTask InitializeAsync()
    {
        await _ordering.InitializeAsync();

        _factory = new AssistantFactory { OrderingAddress = _ordering.Address };
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _ordering.DisposeAsync();
    }

    [Fact]
    public void The_tool_is_one_the_read_only_policy_admits()
    {
        ToolDescriptor tool = _factory.Services.GetRequiredService<RegularPurchasesTool>()
            .Tools.Single(t => t.Name == RegularPurchasesTool.ListRegularPurchases);

        ToolPolicy.ReadOnly.Refusal(tool).ShouldBeNull();
        tool.Side.ShouldBe(ToolSide.Server);
    }

    [Theory]
    [MemberData(nameof(Interactions))]
    public async Task The_tool_tells_the_model_what_the_contract_implies(string description)
    {
        RegularPurchasesInteraction interaction = RegularPurchasesContract.Named(description);
        IReadOnlyDictionary<string, Guid> published = _ordering.Publish(interaction);

        ToolOutcome outcome = await AskAsync();

        // The provider run's own verification, so the stub is an Ordering the real one could be (ADR-023).
        _ordering.VerifyLast(interaction, published);
        outcome.Ok.ShouldBeTrue(outcome.Content);
        using JsonDocument body = JsonDocument.Parse(outcome.Content);
        body.RootElement.GetProperty("recorded").GetBoolean().ShouldBe(!interaction.SwitchedOff);
        body.RootElement.GetProperty("leftOut").GetInt32().ShouldBe(0);
        body.RootElement.GetProperty("products").EnumerateArray()
            .Select(p => (p.GetProperty("productId").GetGuid(), p.GetProperty("supply").GetString()))
            .ShouldBe(interaction.Then.Select(t => (published[t.Alias], (string?)t.Supply)));
    }

    [Fact]
    public async Task What_is_running_out_comes_first_what_lapsed_last_and_the_rest_is_counted()
    {
        for (int i = 0; i < RegularPurchaseList.MaxProducts; i++)
            Holds(i % 2 == 0 ? "lapsed" : "stocked");

        Holds("running_out");

        using JsonDocument body = JsonDocument.Parse((await AskAsync()).Content);

        string?[] supplies =
        [
            .. body.RootElement.GetProperty("products").EnumerateArray()
                .Select(product => product.GetProperty("supply").GetString())
        ];
        supplies.Length.ShouldBe(RegularPurchaseList.MaxProducts);
        supplies[0].ShouldBe("running_out");
        supplies[1].ShouldBe("stocked");
        supplies[^1].ShouldBe("lapsed");
        body.RootElement.GetProperty("leftOut").GetInt32().ShouldBe(1);
    }

    [Theory]
    [InlineData("not-a-guid", "stocked", "1")]
    [InlineData("11111111-1111-1111-1111-111111111111", "plenty", "1")]
    [InlineData("11111111-1111-1111-1111-111111111111", "stocked", "one")]
    public async Task A_reply_that_breaks_the_contract_is_ordering_s_fault_and_not_an_answer(
        string product,
        string supply,
        string quantity)
    {
        _ordering.Holds(
            new StubPurchase(product, "Milk", supply, quantity, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        (await AskAsync()).Content.ShouldBe(OrderingUnavailable);
    }

    [Fact]
    public async Task Ordering_failing_is_a_code_and_never_the_failure_s_own_text()
    {
        for (int attempt = 0; attempt <= AssistantHop.Budget.MaxRetryAttempts; attempt++)
            _ordering.FailNextWith.Enqueue(StatusCode.Internal);

        ToolOutcome outcome = await AskAsync();

        outcome.Ok.ShouldBeFalse();
        outcome.Content.ShouldBe(OrderingUnavailable);
    }

    [Fact]
    public async Task A_token_ordering_no_longer_takes_is_an_expired_sign_in()
    {
        _ordering.FailNextWith.Enqueue(StatusCode.Unauthenticated);

        (await AskAsync()).Content.ShouldBe("""{"error":"sign_in_expired"}""");
    }

    [Fact]
    public async Task Outside_a_turn_there_is_no_credential_and_nothing_is_sent()
    {
        ToolOutcome outcome = await _factory.Services.GetRequiredService<RegularPurchasesTool>().InvokeAsync(
            RegularPurchasesTool.ListRegularPurchases,
            [],
            new ToolContext(new Caller(Guid.CreateVersion7().ToString(), "customer"), "conversation", []),
            Ct);

        outcome.Content.ShouldBe(OrderingUnavailable);
        _ordering.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_turn_calls_ordering_with_the_token_it_was_started_with_and_not_the_host_s_own()
    {
        await RunTurnAsync(Guid.CreateVersion7(), CallerHeader);

        _ordering.Calls.ShouldHaveSingleItem().Authorization.ShouldBe(CallerHeader);
        _factory.Tokens.Scopes.ShouldBeEmpty("the host's own grant would let it ask about anybody");
        _factory.Provider.Requests.Select(r => JsonSerializer.Serialize<object>(r))
            .ShouldAllBe(sent => !sent.Contains("the-customers-own"), "the provider is never shown the token");
    }

    [Fact]
    public async Task Two_customers_turns_at_once_each_call_with_their_own_token()
    {
        // Held until both have started, so each turn makes its call while the other's credential is live.
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _factory.Provider.Hold = hold;

        Task first = RunTurnAsync(Guid.CreateVersion7(), "Bearer first");
        Task second = RunTurnAsync(Guid.CreateVersion7(), "Bearer second");
        await WaitForAsync(() => _factory.Provider.Requests.Count == 2);
        hold.SetResult();
        await Task.WhenAll(first, second);

        _ordering.Calls.Select(c => c.Authorization).ShouldBe(["Bearer first", "Bearer second"], ignoreOrder: true);
    }

    private void Holds(string supply) =>
        _ordering.Holds(
            new StubPurchase(
                Guid.CreateVersion7().ToString(),
                "Milk",
                supply,
                "1",
                DateTimeOffset.UtcNow.AddDays(-9),
                DateTimeOffset.UtcNow));

    private async Task<ToolOutcome> AskAsync() =>
        await _factory.Services.GetRequiredService<TurnCredential>().Under(
            CallerHeader,
            () => _factory.Services.GetRequiredService<RegularPurchasesTool>().InvokeAsync(
                RegularPurchasesTool.ListRegularPurchases,
                [],
                new ToolContext(new Caller(Guid.CreateVersion7().ToString(), "customer"), "conversation", []),
                Ct));

    /// <summary>One turn over HTTP whose first round calls the tool, ended before this returns.</summary>
    private async Task RunTurnAsync(Guid customer, string authorization)
    {
        _factory.Provider.Then(
            new ToolCall("regular", RegularPurchasesTool.ListRegularPurchases, []),
            new RoundEnd(ProviderStop.Done));

        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, customer.ToString());
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);

        using HttpResponseMessage opened = await client.PostAsJsonAsync(
            "/v1/assistant/conversations",
            new
            {
                client = new { name = "shop", version = "1" },
                locale = "en-GB",
                catalogue = Array.Empty<object>(),
                clientTools = Array.Empty<object>()
            },
            Ct);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK);
        string id = (await opened.Content.ReadFromJsonAsync<ConversationOpened>(Ct))!.Id;

        using HttpResponseMessage started = await client.PostAsJsonAsync(
            $"/v1/assistant/conversations/{id}/turns",
            new { text = "What am I running out of?" },
            Ct);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        await WaitForAsync(async () =>
            (await client.GetFromJsonAsync<JsonElement>($"/v1/assistant/conversations/{id}", Ct)).GetRawText()
                .Contains(ScriptedProvider.Reply, StringComparison.Ordinal));
    }

    private static Task WaitForAsync(Func<bool> done) => WaitForAsync(() => Task.FromResult(done()));

    private static async Task WaitForAsync(Func<Task<bool>> done)
    {
        for (int i = 0; i < 400; i++)
        {
            if (await done())
                return;

            await Task.Delay(25, Ct);
        }

        throw new TimeoutException("The turn did not get there within ten seconds.");
    }
}
