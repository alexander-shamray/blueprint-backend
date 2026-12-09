using System.Net;
using System.Net.Http.Json;
using Common.Contracts.Inventory.V1;
using V2 = Common.Contracts.Inventory.V2;
using Inventory.Application.Reservations.GetReservation;
using Inventory.Application.Stock.GetStock;
using Inventory.TestSupport;
using Shouldly;
using Xunit;
using static Inventory.Api.Tests.ReservationTestSupport;

namespace Inventory.Api.Tests;

/// <summary>A version 2 reservation with a fraction, held and given back to the thousandth (ADR-282).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FractionalQuantityTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_fractional_reservation_and_its_release_move_the_counts_by_the_fraction()
    {
        var product = Guid.CreateVersion7();
        var order = Guid.CreateVersion7();
        using HttpClient client = Admin(fixture);

        // Twice, so the second loads the aggregate EF wrote first.
        await SetOnHandAsync(client, product, 5);
        await SetOnHandAsync(client, product, 8);

        await SendAsync(fixture, new V2.ReserveStock(order, [new V2.StockLine(product, 1.125m)]));
        await EventuallyStatus(fixture, order, "Reserved");

        StockDto held = await StockAsync(client, product);
        (held.Available, held.Reserved).ShouldBe((6.875m, 1.125m));
        ReservationDto reservation = (await client.GetFromJsonAsync<ReservationDto>(
            $"/v1/inventory/reservations/{order}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();
        reservation.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(1.125m);

        // The release loads the reservation's lines through EF and gives them back through the ledger.
        await SendAsync(fixture, new ReleaseStock(order));
        await EventuallyStatus(fixture, order, "Released");

        StockDto released = await StockAsync(client, product);
        (released.Available, released.Reserved).ShouldBe((8m, 0m));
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
}
