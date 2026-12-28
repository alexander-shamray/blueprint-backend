using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Inventory.Application.Locations.GetLocations;
using Inventory.Application.Reservations;
using Inventory.Application.Reservations.ReserveStock;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Inventory.TestSupport;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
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
        listed[1].ShouldBe(new LocationDto(north, "WH-NORTH", "North", 1, Enabled: false, "Local", StockAsOf: null));
        (await fixture.OutboxAsync()).ShouldBeEmpty("a location raises nothing, since no other context reads it");
    }

    [Fact]
    public async Task An_importer_reads_the_locations_an_operator_keeps_and_not_by_the_operators_route()
    {
        using HttpClient admin = Admin();
        await CreateAsync(admin, "WH-NORTH", "North", 1);
        using HttpClient importer = fixture.Factory.CreateClient();
        importer.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        importer.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, InventoryPermissions.Import);

        LocationDto[]? read =
            await importer.GetFromJsonAsync<LocationDto[]>("/v1/inventory/imports/locations", Ct);

        read.ShouldBe(await ListAllAsync(admin));
        (await importer.GetAsync(Route, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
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
        listed[1].ShouldBe(
            new LocationDto(north, "WH-NORTH", "North warehouse", 3, Enabled: false, "Local", StockAsOf: null));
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

    [Fact]
    public async Task Enabling_a_location_adds_its_stock_to_each_level_it_holds_and_a_repeat_announces_nothing()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        var product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 2);
        await StockRows.SeedAsync(fixture, product, 3, location: north);

        HttpResponseMessage enabled = await SetEnabledAsync(client, north, true);
        HttpResponseMessage repeat = await SetEnabledAsync(client, north, true);

        enabled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        repeat.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await StockRows.AvailableAsync(fixture, product)).ShouldBe(5);
        (await LevelsStagedAsync(product)).ShouldBe(1, "the repeat moves nothing, so it announces nothing (ADR-321)");
        (await ListAsync(client)).ShouldHaveSingleItem().Enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task Disabling_the_first_location_takes_its_stock_out_of_every_level_it_holds()
    {
        using HttpClient client = Admin();
        var product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 4);

        HttpResponseMessage disabled = await SetEnabledAsync(client, StockRows.FirstLocation, false);

        disabled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await StockRows.AvailableAsync(fixture, product)).ShouldBe(0);
        (await LevelsStagedAsync(product)).ShouldBe(1);
    }

    [Fact]
    public async Task An_external_location_is_enabled_only_on_figures_confirmed_within_the_age()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        (await SetSourceAsync(client, north, "External")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage never = await SetEnabledAsync(client, north, true);
        await ConfirmAsync(north, minutesAgo: 60);
        HttpResponseMessage stale = await SetEnabledAsync(client, north, true);
        await ConfirmAsync(north, minutesAgo: 0);
        HttpResponseMessage fresh = await SetEnabledAsync(client, north, true);
        await ConfirmAsync(north, minutesAgo: 60);
        HttpResponseMessage repeat = await SetEnabledAsync(client, north, true);

        never.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await never.Content.ReadAsStringAsync(Ct)).ShouldContain("location.unconfirmed");
        stale.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "an hour is past the default ten minutes");
        fresh.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        repeat.StatusCode.ShouldBe(HttpStatusCode.NoContent, "the age is checked on a change alone (ADR-321)");
        (await ListAsync(client)).ShouldHaveSingleItem().Enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task A_source_changes_only_while_disabled_and_holding_nothing_and_the_change_clears_the_confirmation()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        var product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 5, location: north);
        (await SetEnabledAsync(client, north, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ReserveAsync(product);

        HttpResponseMessage enabled = await SetSourceAsync(client, north, "External");
        (await SetEnabledAsync(client, north, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        HttpResponseMessage committed = await SetSourceAsync(client, north, "External");
        // The line alone, with nothing counted against it, still holds the source (ADR-321).
        await fixture.ExecuteAsync(
            "UPDATE inventory.LocationStocks SET Committed = 0 WHERE LocationId = {0}",
            north);
        HttpResponseMessage held = await SetSourceAsync(client, north, "External");
        await fixture.ExecuteAsync("UPDATE inventory.Reservations SET Status = N'Released'");
        await ConfirmAsync(north, minutesAgo: 0);
        HttpResponseMessage changed = await SetSourceAsync(client, north, "External");

        enabled.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await enabled.Content.ReadAsStringAsync(Ct)).ShouldContain("location.enabled");
        committed.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await committed.Content.ReadAsStringAsync(Ct)).ShouldContain("location.committed");
        held.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        LocationDto listed = (await ListAsync(client)).ShouldHaveSingleItem();
        listed.StockSource.ShouldBe("External");
        listed.StockAsOf.ShouldBeNull("the figures are the new owner's to confirm");
    }

    [Fact]
    public async Task A_source_change_waits_for_an_amendment_taking_stock_at_the_disabled_location()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        var product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 5, location: north);

        await using AsyncServiceScope amending = fixture.Factory.Services.CreateAsyncScope();
        await using IDbContextTransaction held = await amending.ServiceProvider
            .GetRequiredService<InventoryDbContext>()
            .Database.BeginTransactionAsync(Ct);
        await amending.ServiceProvider
            .GetRequiredService<IStockLedger>()
            .MoveAsync([], [new ReservationLine(new ProductId(product), 1, new LocationId(north))], Ct);

        Task<HttpResponseMessage> change = SetSourceAsync(client, north, "External");
        await Task.WhenAny(change, Task.Delay(TimeSpan.FromSeconds(2), Ct));
        await held.CommitAsync(Ct);

        HttpResponseMessage changed = await change;
        changed.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await changed.Content.ReadAsStringAsync(Ct)).ShouldContain("location.committed");
    }

    [Fact]
    public async Task A_held_reservation_whose_sale_is_settled_does_not_hold_the_source()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        var product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 5, location: north);
        (await SetEnabledAsync(client, north, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ReserveAsync(product);
        (await SetEnabledAsync(client, north, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await fixture.ExecuteAsync("UPDATE inventory.LocationStocks SET Committed = 0 WHERE LocationId = {0}", north);
        await fixture.ExecuteAsync("UPDATE inventory.ReservationLines SET Settled = 1");

        HttpResponseMessage changed = await SetSourceAsync(client, north, "External");

        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, "nothing there moves for a settled line (ADR-332)");
    }

    [Fact]
    public async Task A_flag_or_source_for_an_unknown_location_is_404_and_a_misspelt_one_is_400()
    {
        using HttpClient client = Admin();
        var unknown = Guid.CreateVersion7();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);

        (await SetEnabledAsync(client, unknown, true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SetSourceAsync(client, unknown, "External")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PutAsJsonAsync($"{Route}/{north}/enabled", new { }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest, "an omitted flag binds null and NotNull refuses it");
        (await SetSourceAsync(client, north, "external")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ListAsync(client)).ShouldHaveSingleItem().StockSource.ShouldBe("Local");
    }

    [Fact]
    public async Task A_source_change_settles_a_line_an_older_replica_fulfilled_there()
    {
        using HttpClient client = Admin();
        Guid north = await CreateAsync(client, "WH-NORTH", "North", 1);
        var order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO inventory.Reservations (OrderId, Status, UnavailableProductIds, CreatedAt, UpdatedAt)
            VALUES ({0}, N'Fulfilled', N'[]', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());

            INSERT INTO inventory.ReservationLines (OrderId, ProductId, Quantity, LocationId)
            VALUES ({0}, NEWID(), 2, {1});
            """,
            order,
            north);

        HttpResponseMessage changed = await SetSourceAsync(client, north, "External");

        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.ScalarAsync<bool>(
                "SELECT Value = Settled FROM inventory.ReservationLines WHERE OrderId = {0}",
                order))
            .ShouldBeTrue("its commitment ended with its despatch, so no import may end it again (ADR-332)");
    }

    private static Task<HttpResponseMessage> SetEnabledAsync(HttpClient client, Guid id, bool enabled) =>
        client.PutAsJsonAsync($"{Route}/{id}/enabled", new { enabled }, Ct);

    private static Task<HttpResponseMessage> SetSourceAsync(HttpClient client, Guid id, string stockSource) =>
        client.PutAsJsonAsync($"{Route}/{id}/stock-source", new { stockSource }, Ct);

    // What a successful import writes, at an age the test picks.
    private Task ConfirmAsync(Guid location, int minutesAgo) =>
        fixture.ExecuteAsync(
            "UPDATE inventory.Locations SET StockAsOf = DATEADD(minute, -{1}, SYSDATETIMEOFFSET()) WHERE Id = {0}",
            location,
            minutesAgo);

    private async Task ReserveAsync(Guid product)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Result reserved = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new ReserveStockCommand(Guid.CreateVersion7(), [new(new ProductId(product), 1)]), Ct);
        reserved.IsSuccess.ShouldBeTrue();
    }

    private async Task<int> LevelsStagedAsync(Guid product) =>
        (await fixture.OutboxAsync()).Count(r =>
            r.MessageType.Contains("StockLevelChanged", StringComparison.Ordinal) &&
            r.Payload.Contains(product.ToString(), StringComparison.Ordinal));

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
