using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Exchange.Application.Flows.GetStatus;
using Exchange.Application.Flows.RequestFull;
using Exchange.Application.Journal.GetRefusals;
using Exchange.Application.Sales.GetDocuments;
using Exchange.Application.Sales.ResendDocument;
using Exchange.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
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
    [InlineData("GET", "/v1/exchange/documents")]
    [InlineData("POST", "/v1/exchange/documents/0199e0a0-0000-7000-8000-000000000001/resend")]
    [InlineData("POST", "/v1/exchange/documents/0199e0a0-0000-7000-8000-000000000001/close")]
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

        await using ExchangeApiFactory off = Off();
        using HttpClient client = As(off);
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
        using HttpClient client = As(fixture.Factory);

        (await AskAsync(client, "prices")).ShouldBe(HttpStatusCode.NoContent);
        (await RequestedAsync()).ShouldBe(1);

        (await AskAsync(client, null)).ShouldBe(HttpStatusCode.NoContent);
        (await RequestedAsync()).ShouldBe(2);

        (await AskAsync(client, "Prices")).ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_deployment_that_exchanges_with_nobody_says_so_to_who_asks()
    {
        await using ExchangeApiFactory off = Off();
        using HttpClient client = As(off);

        (await AskAsync(client, null)).ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task The_status_says_how_far_each_locations_sales_were_sent()
    {
        await SeedLaneAsync(lastNumber: 4);
        await SeedDocumentAsync(1, "Accepted", null, minutesAgo: 40);
        await SeedDocumentAsync(2, "Refused", "unknown-batch", minutesAgo: 30);
        await SeedDocumentAsync(3, "Queued", null, minutesAgo: 20);
        await SeedDocumentAsync(4, "Queued", null, minutesAgo: 10);

        using HttpClient client = As(fixture.Factory);
        ExchangeStatus status =
            (await client.GetFromJsonAsync<ExchangeStatus>("/v1/exchange/status", Ct)).ShouldNotBeNull();

        status.OrdersWaiting.ShouldBe(0);
        SalesStatus sales = status.Sales.ShouldHaveSingleItem();
        (sales.Code, sales.LastNumber, sales.LastAnswered, sales.Unsent, sales.OpenRefusals)
            .ShouldBe(("SHOP-1", 4, 2, 2, 1));
        sales.OldestUnsentAt.ShouldNotBeNull().ShouldBeLessThan(DateTimeOffset.UtcNow.AddMinutes(-15));
    }

    [Fact]
    public async Task Refused_documents_are_paged_oldest_first_and_leave_when_dealt_with()
    {
        await SeedLaneAsync(lastNumber: 5);
        Guid second = await SeedDocumentAsync(1, "Refused", "other", minutesAgo: 20);
        Guid first = await SeedDocumentAsync(2, "Accepted", "unknown-document", minutesAgo: 30);
        Guid third = await SeedDocumentAsync(3, "Refused", "unknown-batch", minutesAgo: 10);
        await SeedDocumentAsync(4, "Closed", "other", minutesAgo: 50);
        await SeedDocumentAsync(5, "Accepted", null, minutesAgo: 50);

        using HttpClient client = As(fixture.Factory);
        CursorPage<RefusedDocumentDto> page = await DocumentsAsync(client, "?limit=2");
        page.Items.Select(document => (document.DocumentId, document.Accepted))
            .ShouldBe([(first, true), (second, false)]);
        (await DocumentsAsync(client, $"?limit=2&cursor={Uri.EscapeDataString(page.NextCursor!)}"))
            .Items.ShouldHaveSingleItem().DocumentId.ShouldBe(third);

        (await PostAsync(client, second, "close")).ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(client, second, "close")).ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(client, second, "resend")).ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PostAsync(client, first, "resend")).ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PostAsync(client, Guid.CreateVersion7(), "resend")).ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync(client, Guid.CreateVersion7(), "close")).ShouldBe(HttpStatusCode.NotFound);

        using HttpResponseMessage resent =
            await client.PostAsync($"/v1/exchange/documents/{third}/resend", null, Ct);
        resent.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await resent.Content.ReadFromJsonAsync<ResentDocument>(Ct)).ShouldNotBeNull().Number.ShouldBe(6);
        (await DocumentsAsync(client, "")).Items.ShouldHaveSingleItem().DocumentId.ShouldBe(first);
    }

    /// <summary>A host as one is configured by default, and off the broker, where it would share the fixture's queue.
    /// </summary>
    private ExchangeApiFactory Off() => new(fixture.ConnectionString, HostSmokeTests.UnreachableRabbit);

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

    private static async Task<CursorPage<RefusedDocumentDto>> DocumentsAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<CursorPage<RefusedDocumentDto>>($"/v1/exchange/documents{query}", Ct))
            .ShouldNotBeNull();

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, Guid document, string act)
    {
        using HttpResponseMessage response =
            await client.PostAsync($"/v1/exchange/documents/{document}/{act}", null, Ct);

        return response.StatusCode;
    }

    private Task SeedLaneAsync(int lastNumber) =>
        fixture.ExecuteAsync(
            "INSERT INTO exchange.SaleLanes (LocationId, Code, LastNumber, CountedThrough, Attempts, NextAttemptAt) " +
            "VALUES ({0}, 'SHOP-1', {1}, 0, 0, SYSDATETIMEOFFSET())",
            Shop,
            lastNumber);

    /// <summary>A document of an order of its own, with no line, so no product is wanting.</summary>
    private async Task<Guid> SeedDocumentAsync(int number, string state, string? reason, int minutesAgo)
    {
        Guid document = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO exchange.SaleOrders (OrderId, AwaitsDocuments)
            VALUES ({0}, 0);

            INSERT INTO exchange.SaleDocuments
                (DocumentId, OrderId, LocationId, Number, Content, State, WrittenAt, RefusalReason)
            VALUES ({0}, {0}, {1}, {2}, {3}, {4}, DATEADD(minute, -{5}, SYSDATETIMEOFFSET()), NULLIF({6}, ''));
            """,
            document,
            Shop,
            number,
            """{"PackedAt":"2026-12-23T12:00:00+00:00","Currency":"EUR","Total":0,"Lines":[],"Charges":[]}""",
            state,
            minutesAgo,
            reason ?? "");

        return document;
    }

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
