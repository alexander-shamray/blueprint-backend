using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>ADR-351's <c>search_products</c> and <c>propose_cart</c> over a real gRPC server (§9.7).</summary>
public sealed class CustomerProposalToolTests : IAsyncLifetime
{
    private static readonly Guid Milk = Guid.CreateVersion7();

    private static readonly Guid Beans = Guid.CreateVersion7();

    private static readonly ToolContext Context =
        new(new Caller(Guid.CreateVersion7().ToString(), "customer"), "conversation", []);

    private readonly StubCatalog _catalog = new();

    private BffFactory _factory = null!;

    public static TheoryData<string> Searched => [.. PricingContract.Searches.Select(s => s.Description)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CustomerReadTools Tools => _factory.Services.GetRequiredService<CustomerReadTools>();

    public async ValueTask InitializeAsync()
    {
        await _catalog.InitializeAsync();

        _factory = new BffFactory { PricingAddress = _catalog.Address };
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _catalog.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(Searched))]
    public async Task The_model_is_told_what_the_contract_says_is_found(string description)
    {
        SearchInteraction interaction = PricingContract.Search(description);
        IReadOnlyDictionary<string, Guid> published = _catalog.Publish(interaction.Given);

        ToolOutcome outcome = await SearchAsync(interaction.Query, interaction.Currency);

        // Nothing found is an answer, and no refusal: the model says so rather than trying the tool again.
        outcome.Ok.ShouldBeTrue(outcome.Content);
        using JsonDocument body = JsonDocument.Parse(outcome.Content);
        body.RootElement.GetProperty("products").EnumerateArray()
            .Select(p => p.GetProperty("productId").GetGuid())
            .ShouldBe(interaction.Found.Select(alias => published[alias]));

        // The provider run's own verification, so the stub is a Catalog the real one could be (ADR-023).
        PricingContract.Verify(interaction, published, _catalog.SearchReplies.ShouldHaveSingleItem());
    }

    [Fact]
    public async Task A_product_found_says_how_it_is_sold_and_the_query_read_in_its_place()
    {
        Stock(Beans, "Arabica beans", 18.00m, "KGM", "0.250");
        _catalog.CorrectedQuery = "beans";

        ToolOutcome outcome = await SearchAsync("baens", "gbp");

        using JsonDocument body = JsonDocument.Parse(outcome.Content);
        body.RootElement.GetProperty("correctedQuery").GetString().ShouldBe("beans");
        JsonElement product = body.RootElement.GetProperty("products").EnumerateArray().ShouldHaveSingleItem();
        product.GetProperty("name").GetString().ShouldBe("Arabica beans");
        product.GetProperty("price").GetProperty("amount").GetDecimal().ShouldBe(18.00m);
        product.GetProperty("unit").GetString().ShouldBe("KGM");
        product.GetProperty("quantityStep").GetDecimal().ShouldBe(0.25m);
        outcome.Shown.ShouldBeNull("a search is the model's to read, and the customer is shown the proposal");
        _catalog.Searches.ShouldHaveSingleItem().Limit.ShouldBe(CustomerReadTools.SearchLimit);
    }

    [Fact]
    public async Task A_search_that_fails_is_a_code_and_never_the_failure_s_own_text()
    {
        Stock(Milk, "Oat milk", 2.10m);

        (await SearchAsync(" ", "GBP")).Content.ShouldContain("query_missing");
        (await SearchAsync("milk", "pounds")).Content.ShouldContain("currency_not_an_iso_code");
        _catalog.Searches.ShouldBeEmpty();

        _catalog.FailNextWith.Enqueue(StatusCode.InvalidArgument);
        (await SearchAsync("milk", "GBP")).Content.ShouldBe("""{"error":"query_too_long"}""");

        _catalog.RawAmount = "-1.00";
        (await SearchAsync("milk", "GBP")).Content.ShouldBe("""{"error":"catalog_unavailable"}""");
    }

    [Fact]
    public async Task A_proposal_is_priced_here_and_shown_to_the_client_as_the_model_reads_it()
    {
        Stock(Milk, "Oat milk", 2.10m);
        Stock(Beans, "Arabica beans", 18.00m, "KGM", "0.250");

        ToolOutcome outcome = await ProposeAsync("gbp", (Milk, "2"), (Beans, "0.75"));

        outcome.Ok.ShouldBeTrue(outcome.Content);
        JsonObject shown = outcome.Shown.ShouldNotBeNull();
        JsonNode.DeepEquals(shown, JsonNode.Parse(outcome.Content)).ShouldBeTrue();

        CartProposal proposal = shown.Deserialize<CartProposal>(JsonSerializerOptions.Web).ShouldNotBeNull();
        proposal.Currency.ShouldBe("GBP");
        proposal.Lines.Select(l => (l.ProductId, l.Name, l.Amount, l.Quantity, l.LineTotal, l.Unit, l.QuantityStep))
            .ShouldBe(
            [
                (Milk, "Oat milk", 2.10m, 2m, 4.20m, "C62", 1m),
                (Beans, "Arabica beans", 18.00m, 0.75m, 13.50m, "KGM", 0.25m)
            ]);
        proposal.Total.ShouldBe(17.70m);
    }

    [Fact]
    public async Task A_proposal_the_shop_would_not_price_whole_names_the_products_and_is_not_shown()
    {
        Guid euro = Guid.CreateVersion7();
        Stock(Milk, "Oat milk", 2.10m);
        Stock(Beans, "Arabica beans", 0.01m, "KGM", "0.250");
        _catalog.Prices[euro] = ("Feta", 4.00m, "EUR");

        await RefusedAsync("product_not_offered", [euro], (Milk, "1"), (euro, "1"));
        await RefusedAsync("quantity_off_step", [Milk], (Milk, "1.5"), (Beans, "1"));
        await RefusedAsync("quantity_below_minor_unit", [Beans], (Milk, "1"), (Beans, "0.25"));
    }

    [Fact]
    public async Task A_proposal_out_of_bounds_is_refused_before_any_call()
    {
        await RefusedAsync("quantity_out_of_bounds", [Milk], (Milk, "0"));
        await RefusedAsync("quantity_out_of_bounds", [Milk], (Milk, "999.1"));
        await RefusedAsync("quantity_out_of_bounds", [Milk], (Milk, "1e400"));
        await RefusedAsync("quantity_out_of_bounds", [Milk], (Milk, "\"2\""));
        await RefusedAsync("product_named_twice", [Milk], (Milk, "1"), (Milk, "2"));

        (await ProposeAsync("pounds", (Milk, "1"))).Content.ShouldContain("currency_not_an_iso_code");
        (await ProposeAsync("GBP")).Content.ShouldContain("lines_missing_or_too_many");
        (await ProposeAsync("GBP", [.. Enumerable.Repeat((Milk, "1"), CartProposal.MaxLines + 1)]))
            .Content.ShouldContain("lines_missing_or_too_many");
        (await Tools.InvokeAsync(
            CustomerReadTools.ProposeCart,
            JsonNode.Parse("""{"currency":"GBP","lines":[null]}""")!.AsObject(),
            Context,
            Ct)).Content.ShouldContain("product_id_not_a_uuid");

        _catalog.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_reply_that_breaks_the_contract_is_catalog_s_fault_and_not_a_proposal()
    {
        Stock(Milk, "Oat milk", 2.10m);

        _catalog.RawAmount = "two pounds";
        await RefusedAsync("catalog_unavailable", [], (Milk, "1"));
        _catalog.RawAmount = null;
        _catalog.RawCurrency = "EUR";
        await RefusedAsync("catalog_unavailable", [], (Milk, "1"));
        _catalog.RawCurrency = null;
        _catalog.DuplicateEveryPrice = true;
        await RefusedAsync("catalog_unavailable", [], (Milk, "1"));
        _catalog.DuplicateEveryPrice = false;
        _catalog.Units[Milk] = ("C62", "0");
        await RefusedAsync("catalog_unavailable", [], (Milk, "1"));
        _catalog.Units.Clear();
        Stock(Beans, "Arabica beans", 18.00m);
        _catalog.AlsoAnswerWith.Add(Beans);
        await RefusedAsync("catalog_unavailable", [], (Milk, "1"));
    }

    /// <summary>The whole way: the model asks, and the customer's client reads the proposal from the turn.</summary>
    [Fact]
    public async Task The_customer_s_client_reads_the_proposal_from_the_conversation()
    {
        Stock(Milk, "Oat milk", 2.10m);
        await using AssistantFactory factory = new() { PricingAddress = _catalog.Address };
        factory.Provider.Then(
            new ToolCall("propose", CustomerReadTools.ProposeCart, Proposal("GBP", (Milk, "3"))),
            new RoundEnd(ProviderStop.Done));
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        HttpResponseMessage opened = await client.PostAsJsonAsync(
            "/v1/assistant/conversations",
            new
            {
                client = new { name = "web", version = "1.0.0" },
                locale = "en-GB",
                catalogue = Array.Empty<object>(),
                clientTools = Array.Empty<object>()
            },
            Ct);
        string id = (await opened.Content.ReadFromJsonAsync<ConversationOpened>(Ct)).ShouldNotBeNull().Id;
        (await client.PostAsJsonAsync($"/v1/assistant/conversations/{id}/turns", new { text = "Milk, please" }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        string? finished = null;
        using (HttpResponseMessage stream = await client.GetAsync(
            $"/v1/assistant/conversations/{id}/events",
            HttpCompletionOption.ResponseHeadersRead,
            Ct))
        using (StreamReader reader = new(await stream.Content.ReadAsStreamAsync(Ct)))
        {
            string? name = null;

            // Read to the turn's end, so the view below is the settled one.
            while (await reader.ReadLineAsync(Ct) is { } line && name != "turn_ended")
            {
                if (line.StartsWith("event: ", StringComparison.Ordinal))
                    name = line["event: ".Length..];
                else if (name == "tool_finished" && line.StartsWith("data: ", StringComparison.Ordinal))
                    finished = line["data: ".Length..];
            }
        }

        JsonElement view = await client.GetFromJsonAsync<JsonElement>($"/v1/assistant/conversations/{id}", Ct);
        JsonElement item = view.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("kind").GetString() == "tool");

        JsonElement shown = JsonDocument.Parse(finished.ShouldNotBeNull()).RootElement.GetProperty("result");
        shown.GetProperty("total").GetDecimal().ShouldBe(6.30m);
        shown.GetProperty("lines").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("productId").GetGuid().ShouldBe(Milk);
        JsonElement.DeepEquals(item.GetProperty("result"), shown).ShouldBeTrue("a reloaded client reads the same");
    }

    private void Stock(Guid product, string name, decimal amount, string unit = "C62", string step = "1.000")
    {
        _catalog.Prices[product] = (name, amount, "GBP");
        _catalog.Units[product] = (unit, step);
    }

    private async Task RefusedAsync(
        string code,
        IReadOnlyList<Guid> products,
        params (Guid Product, string Quantity)[] lines)
    {
        ToolOutcome outcome = await ProposeAsync("GBP", lines);

        outcome.Ok.ShouldBeFalse();
        outcome.Shown.ShouldBeNull();
        using JsonDocument body = JsonDocument.Parse(outcome.Content);
        body.RootElement.GetProperty("error").GetString().ShouldBe(code);
        Guid[] named = body.RootElement.TryGetProperty("products", out JsonElement about)
            ? [.. about.EnumerateArray().Select(p => p.GetGuid())]
            : [];
        named.ShouldBe(products);
    }

    private async Task<ToolOutcome> SearchAsync(string query, string currency) =>
        await Tools.InvokeAsync(
            CustomerReadTools.SearchProducts,
            new JsonObject { ["query"] = query, ["currency"] = currency },
            Context,
            Ct);

    private async Task<ToolOutcome> ProposeAsync(string currency, params (Guid Product, string Quantity)[] lines) =>
        await Tools.InvokeAsync(CustomerReadTools.ProposeCart, Proposal(currency, lines), Context, Ct);

    // Parsed from text, as the adapter hands a call's input over, so a number is read as it is in a real turn.
    private static JsonObject Proposal(string currency, params (Guid Product, string Quantity)[] lines)
    {
        IEnumerable<string> items = lines.Select(l => $$"""{"product_id":"{{l.Product}}","quantity":{{l.Quantity}}}""");

        return JsonNode.Parse($$"""{"currency":"{{currency}}","lines":[{{string.Join(',', items)}}]}""")!.AsObject();
    }
}
