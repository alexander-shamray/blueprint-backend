using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Exchange.Application.Flows;
using Exchange.Application.Flows.GetStatus;
using Exchange.Application.Flows.RequestFull;
using Exchange.Application.Journal.GetRefusals;
using Exchange.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>What a person sees of the exchange, and may ask of it (ADR-368).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ExchangeEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Shop = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("GET", "/v1/exchange/status")]
    [InlineData("GET", "/v1/exchange/refusals")]
    [InlineData("POST", "/v1/exchange/full")]
    public async Task Each_route_is_the_permissions_holders_alone(string method, string route)
    {
        using HttpClient anonymous = fixture.Factory.CreateClient();
        using HttpClient customer = As(fixture.Factory, "catalog:read");

        (await SendAsync(anonymous, method, route)).ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(customer, method, route)).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_status_says_how_far_each_flow_has_been_read_and_that_nothing_moves_while_off()
    {
        await SeedFlowAsync("products", "Products", null, failing: true);
        await SeedFlowAsync($"stock:{Shop}", "Stock", Shop, failing: false);
        await SeedRefusalAsync($"stock:{Shop}", "MILK", minutesAgo: 5);

        using HttpClient client = As(fixture.Factory);
        ExchangeStatus status =
            (await client.GetFromJsonAsync<ExchangeStatus>("/v1/exchange/status", Ct)).ShouldNotBeNull();

        status.On.ShouldBeFalse();
        status.Flows.Select(flow => (flow.Flow, flow.LocationId, flow.OpenRefusals))
            .ShouldBe([("products", null, 0), ("stock", Shop, 1)]);
        status.Flows[0].FailingSince.ShouldNotBeNull();
        status.Flows[1].FailingSince.ShouldBeNull();
    }

    [Fact]
    public async Task The_journal_is_paged_oldest_first_and_narrowed_to_a_flow()
    {
        await SeedFlowAsync("products", "Products", null, failing: false);
        await SeedFlowAsync($"stock:{Shop}", "Stock", Shop, failing: false);
        await SeedRefusalAsync("products", "SECOND", minutesAgo: 20);
        await SeedRefusalAsync($"stock:{Shop}", "FIRST", minutesAgo: 30);
        await SeedRefusalAsync("products", "THIRD", minutesAgo: 10);

        using HttpClient client = As(fixture.Factory);
        CursorPage<RefusalDto> page = await RefusalsAsync(client, "?limit=2");
        page.Items.Select(refusal => refusal.ExternalId).ShouldBe(["FIRST", "SECOND"]);
        page.Items[0].LocationId.ShouldBe(Shop);

        CursorPage<RefusalDto> next =
            await RefusalsAsync(client, $"?limit=2&cursor={Uri.EscapeDataString(page.NextCursor!)}");
        next.Items.ShouldHaveSingleItem().ExternalId.ShouldBe("THIRD");
        next.NextCursor.ShouldBeNull();

        (await RefusalsAsync(client, "?flow=products")).Items.Select(refusal => refusal.ExternalId)
            .ShouldBe(["SECOND", "THIRD"]);
        (await SendAsync(client, "GET", "/v1/exchange/refusals?flow=orders")).ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Everything_may_be_asked_for_again_a_flow_at_a_time_or_at_once()
    {
        await SeedFlowAsync("products", "Products", null, failing: false);
        await SeedFlowAsync("prices", "Prices", null, failing: false);
        await using WebApplicationFactory<Program> on = fixture.Factory.WithWebHostBuilder(web =>
            web.ConfigureTestServices(services => services.AddSingleton(new ExchangeSwitch(true))));
        using HttpClient client = As(on);

        (await AskAsync(client, "prices")).ShouldBe(HttpStatusCode.NoContent);
        (await RequestedAsync()).ShouldBe(1);

        (await AskAsync(client, null)).ShouldBe(HttpStatusCode.NoContent);
        (await RequestedAsync()).ShouldBe(2);

        (await AskAsync(client, "Prices")).ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_deployment_that_exchanges_with_nobody_says_so_to_who_asks()
    {
        using HttpClient client = As(fixture.Factory);

        (await AskAsync(client, null)).ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    private static HttpClient As(WebApplicationFactory<Program> host, string permission = ExchangePermissions.Admin)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, permission);

        return client;
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string route)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), route);
        if (method == "POST")
            request.Content = JsonContent.Create(new RequestFullCommand());
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> AskAsync(HttpClient client, string? flow)
    {
        using HttpResponseMessage response =
            await client.PostAsJsonAsync("/v1/exchange/full", new RequestFullCommand(flow), Ct);

        return response.StatusCode;
    }

    private static async Task<CursorPage<RefusalDto>> RefusalsAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<CursorPage<RefusalDto>>($"/v1/exchange/refusals{query}", Ct))
            .ShouldNotBeNull();

    private Task<int> RequestedAsync() =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM exchange.ImportFlows WHERE FullRequestedAt IS NOT NULL");

    private Task SeedFlowAsync(string id, string kind, Guid? location, bool failing) =>
        fixture.ExecuteAsync(
            "INSERT INTO exchange.ImportFlows (Id, Kind, LocationId, More, [Full], FailingSince) " +
            "VALUES ({0}, {1}, TRY_CAST({2} AS uniqueidentifier), 0, 0, " +
            "CASE WHEN {3} = 1 THEN SYSDATETIMEOFFSET() END)",
            id,
            kind,
            location?.ToString() ?? "",
            failing);

    private Task SeedRefusalAsync(string flow, string externalId, int minutesAgo) =>
        fixture.ExecuteAsync(
            "INSERT INTO exchange.Refusals " +
            "(Id, Flow, Subject, Batch, Reason, Message, FirstSeenAt, LastSeenAt, SeenCount) " +
            "VALUES (NEWID(), {0}, {1}, '', 'product.not_found', NULL, " +
            "DATEADD(minute, -{2}, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET(), 1)",
            flow,
            externalId,
            minutesAgo);
}
