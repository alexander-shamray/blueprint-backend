using System.Net;
using System.Net.Http.Json;
using Common.Contracts.Inventory.V1;
using Inventory.Application.Reservations.GetReservation;
using Inventory.Application.Stock.GetStock;
using Inventory.TestSupport;
using Shouldly;
using Xunit;
using static Inventory.Api.Tests.ReservationTestSupport;

namespace Inventory.Api.Tests;

/// <summary>§7.4: the next release widens these columns under this one, whose paths all go on (ADR-282).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class WidenedQuantityTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await SetTypeAsync("decimal(19,3)");
    }

    public async ValueTask DisposeAsync() => await SetTypeAsync("int");

    [Fact]
    public async Task A_stock_take_a_reservation_and_its_release_still_run()
    {
        var product = Guid.CreateVersion7();
        var order = Guid.CreateVersion7();
        using HttpClient client = Admin(fixture);

        // Twice, so the second loads the aggregate EF wrote first.
        await SetOnHandAsync(client, product, 5);
        await SetOnHandAsync(client, product, 8);

        await SendAsync(fixture, new ReserveStock(order, [new StockLine(product, 3)]));
        await EventuallyStatus(fixture, order, "Reserved");

        StockDto held = await StockAsync(client, product);
        (held.Available, held.Reserved).ShouldBe((5, 3));
        ReservationDto reservation = (await client.GetFromJsonAsync<ReservationDto>(
            $"/v1/inventory/reservations/{order}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();
        reservation.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(3);

        // The release loads the reservation's lines through EF and gives them back through the ledger.
        await SendAsync(fixture, new ReleaseStock(order));
        await EventuallyStatus(fixture, order, "Released");

        StockDto released = await StockAsync(client, product);
        (released.Available, released.Reserved).ShouldBe((8, 0));
    }

    private static async Task SetOnHandAsync(HttpClient client, Guid product, int onHand)
    {
        HttpResponseMessage put = await client.PutAsJsonAsync(
            $"/v1/inventory/stock/{product}",
            new { onHand },
            TestContext.Current.CancellationToken);

        put.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private static async Task<StockDto> StockAsync(HttpClient client, Guid product) =>
        (await client.GetFromJsonAsync<StockDto>(
            $"/v1/inventory/stock/{product}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();

    private Task SetTypeAsync(string type) =>
        fixture.ExecuteAsync(
            $"""
            ALTER TABLE inventory.StockItems ALTER COLUMN Available {type} NOT NULL;
            ALTER TABLE inventory.StockItems ALTER COLUMN Reserved {type} NOT NULL;
            ALTER TABLE inventory.ReservationLines ALTER COLUMN Quantity {type} NOT NULL;
            """);
}
