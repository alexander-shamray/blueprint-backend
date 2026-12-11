using System.Net;
using System.Net.Http.Json;
using Inventory.Application.Locations.GetLocations;
using Inventory.TestSupport;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>ADR-317's routes over HTTP, the registered pipeline and SQL Server.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class LocationEndpointsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Route = "/v1/inventory/locations";

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Admin() => ReservationTestSupport.Admin(fixture);

    [Fact]
    public async Task A_created_location_is_listed_disabled_in_rank_order()
    {
        using HttpClient client = Admin();

        Guid south = await CreateAsync(client, "WH-SOUTH", "South", 2);
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);

        LocationDto[] listed = await ListAllAsync(client);
        listed.Select(l => l.LocationId).ShouldBe([StockRows.FirstLocation, north, south]);
        listed[1].ShouldBe(new LocationDto(north, "WH-NORTH", "North", 1, Enabled: false));
        (await fixture.OutboxAsync()).ShouldBeEmpty("a location raises nothing, since no other context reads it");
    }

    [Fact]
    public async Task A_second_location_with_a_code_already_held_is_refused_with_422()
    {
        using HttpClient client = Admin();
        await CreateAsync(client, "WH-NORTH", "North", 1);

        HttpResponseMessage second = await PostAsync(client, "WH-NORTH", "Other", 2);

        second.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await second.Content.ReadAsStringAsync(Ct)).ShouldContain("location.code_taken");
        (await ListAsync(client)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task A_creation_repeated_under_one_command_id_adds_one_location_and_answers_its_id_again()
    {
        using HttpClient client = Admin();
        var commandId = Guid.CreateVersion7();

        HttpResponseMessage first = await PostAsync(client, "WH-NORTH", "North", 1, commandId);
        HttpResponseMessage repeat = await PostAsync(client, "WH-NORTH", "North", 1, commandId);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        repeat.StatusCode.ShouldBe(HttpStatusCode.OK, "the replay answers as the first did (§8.5)");
        (await repeat.Content.ReadFromJsonAsync<Guid>(Ct)).ShouldBe(await first.Content.ReadFromJsonAsync<Guid>(Ct));
        (await ListAsync(client)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task A_rename_and_a_rerank_move_the_name_and_the_order_and_keep_the_code()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        Guid south = await CreateAsync(client, "WH-SOUTH", "South", 2);

        HttpResponseMessage renamed = await client.PutAsJsonAsync(
            $"{Route}/{north}/name",
            new { name = "North warehouse" },
            Ct);
        HttpResponseMessage reranked = await client.PutAsJsonAsync($"{Route}/{north}/rank", new { rank = 3 }, Ct);

        renamed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        reranked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        LocationDto[] listed = await ListAsync(client);
        listed.Select(l => l.LocationId).ShouldBe([south, north]);
        listed[1].ShouldBe(new LocationDto(north, "WH-NORTH", "North warehouse", 3, Enabled: false));
    }

    [Fact]
    public async Task A_rename_or_a_rerank_of_an_unknown_location_is_404()
    {
        using HttpClient client = Admin();
        var unknown = Guid.CreateVersion7();

        (await client.PutAsJsonAsync($"{Route}/{unknown}/name", new { name = "North" }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PutAsJsonAsync($"{Route}/{unknown}/rank", new { rank = 1 }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_omitted_rank_is_400_and_moves_nothing()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 4);

        HttpResponseMessage put = await client.PutAsJsonAsync($"{Route}/{north}/rank", new { }, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "an omitted rank binds null and NotNull refuses it");
        (await ListAsync(client)).ShouldHaveSingleItem().Rank.ShouldBe(4);
    }

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string code,
        string name,
        int rank,
        Guid? commandId = null) =>
        client.PostAsJsonAsync(Route, new { commandId = commandId ?? Guid.CreateVersion7(), code, name, rank }, Ct);

    private static async Task<Guid> CreateAsync(HttpClient client, string code, string name, int rank)
    {
        HttpResponseMessage response = await PostAsync(client, code, name, rank);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));

        return await response.Content.ReadFromJsonAsync<Guid>(Ct);
    }

    // The first location every reset puts back is left out, so each test reads what it made.
    private static async Task<LocationDto[]> ListAsync(HttpClient client) =>
        [.. (await ListAllAsync(client)).Where(l => l.LocationId != StockRows.FirstLocation)];

    private static async Task<LocationDto[]> ListAllAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<LocationDto[]>(Route, Ct))!;
}
