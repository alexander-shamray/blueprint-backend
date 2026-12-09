using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Ordering.Application.Orders.GetOrders;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>Staff's order list over HTTP: who may read it, what each filter keeps, and when a buyer shows
/// (ADR-274).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderListTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string WithPersonalData =
        $"{OrderingPermissions.List} {GetOrdersHandler.PersonalDataPermission}";

    private static readonly Guid Staff = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly Guid Buyer = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Staff_get_every_customer_s_orders_newest_first()
    {
        Guid older = await SeedAsync("Shipped", Noon.AddHours(-1), customer: Guid.NewGuid());
        Guid newer = await SeedAsync("Cancelled", Noon, cancelReason: "payment_declined");

        CursorPage<StaffOrderDto> page = await ListAsync("");

        page.Items.Select(o => o.OrderId).ShouldBe([newer, older]);
        page.NextCursor.ShouldBeNull();

        StaffOrderDto first = page.Items[0];
        first.Status.ShouldBe("Cancelled");
        first.Total.ShouldBe(12.5m);
        first.Currency.ShouldBe("EUR");
        first.LineCount.ShouldBe(2);
        first.PlacedAt.ShouldBe(Noon);
        first.UpdatedAt.ShouldBe(Noon.AddMinutes(1));
        first.CancelReason.ShouldBe("payment_declined");
        first.ReviewReasons.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_status_keeps_only_the_orders_in_it()
    {
        Guid waiting = await SeedAsync("AwaitingPayment", Noon);
        await SeedAsync("Shipped", Noon);

        (await IdsAsync("?status=AwaitingPayment")).ShouldBe([waiting]);
        (await IdsAsync("?status=")).Length.ShouldBe(2, "an empty status is no filter");
    }

    [Fact]
    public async Task An_age_is_two_instants_of_which_the_later_is_excluded()
    {
        Guid old = await SeedAsync("AwaitingPayment", Noon.AddHours(-2));
        Guid middle = await SeedAsync("AwaitingPayment", Noon.AddHours(-1));
        Guid recent = await SeedAsync("AwaitingPayment", Noon);

        (await IdsAsync("?placedBefore=2026-12-01T12:00:00Z")).ShouldBe([middle, old]);
        (await IdsAsync("?placedFrom=2026-12-01T11:00:00Z")).ShouldBe([recent, middle]);
        (await IdsAsync("?placedFrom=2026-12-01T11:00:00Z&placedBefore=2026-12-01T12:00:00Z")).ShouldBe([middle]);
    }

    [Fact]
    public async Task The_review_flag_keeps_the_orders_in_the_queue_or_the_ones_out_of_it()
    {
        Guid flagged = await SeedAsync("Confirmed", Noon);
        Guid clear = await SeedAsync("Confirmed", Noon.AddHours(-1));
        await FlagAsync(flagged, "not_despatched", Noon.AddMinutes(5));
        await FlagAsync(flagged, "capture_failed", Noon.AddMinutes(1));

        CursorPage<StaffOrderDto> page = await ListAsync("?review=true");

        // One row for two reasons, the earliest raised first.
        StaffOrderDto order = page.Items.ShouldHaveSingleItem();
        order.OrderId.ShouldBe(flagged);
        order.ReviewReasons.ShouldBe(["capture_failed", "not_despatched"]);

        (await IdsAsync("?review=false")).ShouldBe([clear]);
    }

    [Fact]
    public async Task An_order_id_finds_that_order_and_still_obeys_the_other_filters()
    {
        Guid wanted = await SeedAsync("Shipped", Noon);
        await SeedAsync("Shipped", Noon);

        (await IdsAsync($"?orderId={wanted}")).ShouldBe([wanted]);
        (await IdsAsync($"?orderId={wanted}&status=Cancelled")).ShouldBeEmpty();
        (await IdsAsync($"?orderId={Guid.NewGuid()}")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("&status=Shipped")]
    [InlineData("&placedBefore=2026-12-01T13:00:00Z")]
    public async Task The_cursor_walks_every_order_once_across_a_tie_on_the_time(string filter)
    {
        // Three at one instant, so a page boundary falls inside the tie.
        List<Guid> seeded = [];
        for (int i = 0; i < 3; i++)
            seeded.Add(await SeedAsync("Shipped", Noon));
        seeded.Add(await SeedAsync("Shipped", Noon.AddHours(-1)));

        List<Guid> walked = [];
        string? cursor = null;
        do
        {
            CursorPage<StaffOrderDto> page = await ListAsync($"?limit=2{filter}&cursor={cursor}");
            walked.AddRange(page.Items.Select(o => o.OrderId));
            cursor = page.NextCursor;
        }
        while (cursor is not null && walked.Count < 10);

        walked.ShouldBe(seeded, ignoreOrder: true);
        walked[^1].ShouldBe(seeded[^1]);
    }

    [Fact]
    public async Task A_cursor_above_the_age_asked_for_does_not_widen_it()
    {
        Guid old = await SeedAsync("Shipped", Noon.AddHours(-2));
        await SeedAsync("Shipped", Noon);
        string cursor = Cursor.Encode(Noon.AddHours(1), Guid.NewGuid());

        (await IdsAsync($"?placedBefore=2026-12-01T11:00:00Z&cursor={cursor}")).ShouldBe([old]);
    }

    [Fact]
    public async Task A_summary_whose_placement_has_not_landed_is_not_listed()
    {
        // A status event may be applied first, and leaves the row without a total (§6.6).
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.OrderSummaries (OrderId, Status, UpdatedAt) VALUES ({0}, 'Shipped', {1})",
            order,
            Noon);

        (await IdsAsync("")).ShouldBeEmpty();
        (await IdsAsync($"?orderId={order}")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_buyer_shows_only_under_the_permission_for_personal_data()
    {
        await SeedAsync("Shipped", Noon);

        string masked = await BodyAsync(OrderingPermissions.List);
        masked.ShouldNotContain(Buyer.ToString());
        masked.ShouldNotContain("1 Rue Exemple");
        masked.ShouldNotContain("1234#");
        (await ListAsync("")).Items.ShouldHaveSingleItem().Buyer.ShouldBeNull();

        StaffOrderDto shown = (await ListAsync("", WithPersonalData)).Items.ShouldHaveSingleItem();
        OrderBuyerDto buyer = shown.Buyer.ShouldNotBeNull();
        buyer.CustomerId.ShouldBe(Buyer);
        buyer.ShippingAddress.Line1.ShouldBe("1 Rue Exemple");
        buyer.ShippingAddress.Line2.ShouldBe("Apt 2");
        buyer.ShippingAddress.City.ShouldBe("Paris");
        buyer.ShippingAddress.PostalCode.ShouldBe("75001");
        buyer.ShippingAddress.Country.ShouldBe("FR");

        // The address is the order request's, its delivery details included (ADR-286).
        buyer.ShippingAddress.Apartment.ShouldBe("12");
        buyer.ShippingAddress.Entrance.ShouldBeNull();
        buyer.ShippingAddress.EntryCode.ShouldBe("1234#");
        buyer.ShippingAddress.LeaveAtDoor.ShouldBeTrue();
        buyer.ShippingAddress.Latitude.ShouldBe(48.860611m);
        buyer.ShippingAddress.Longitude.ShouldBe(2.337644m);
    }

    [Fact]
    public async Task An_erased_order_stays_on_the_list_with_no_buyer()
    {
        Guid order = await SeedAsync("Shipped", Noon, customer: Guid.Empty);

        StaffOrderDto listed = (await ListAsync("", WithPersonalData)).Items.ShouldHaveSingleItem();

        listed.OrderId.ShouldBe(order);
        listed.Buyer.ShouldBeNull("the empty id is an erased order's, and names nobody");
    }

    [Theory]
    [InlineData("orders:write orders:cancel orders:saga-read orders:admin")]
    [InlineData(GetOrdersHandler.PersonalDataPermission)]
    public async Task Another_order_permission_is_refused(string permissions)
    {
        HttpResponseMessage response = await GetAsync("", permissions);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_unauthenticated_caller_gets_401()
    {
        HttpResponseMessage response = await GetAsync("", permissions: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("?status=Lost")]
    [InlineData("?orderId=not-a-guid")]
    [InlineData("?placedBefore=yesterday")]
    public async Task A_filter_that_cannot_be_read_is_400_and_never_the_whole_list(string query)
    {
        HttpResponseMessage response = await GetAsync(query, OrderingPermissions.List);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_limit_outside_the_bounds_is_clamped()
    {
        await SeedAsync("Shipped", Noon);
        await SeedAsync("Shipped", Noon.AddHours(-1));

        (await IdsAsync("?limit=0")).Length.ShouldBe(1);
        (await IdsAsync("?limit=100000")).Length.ShouldBe(2);
    }

    // The order and its summary, as the aggregate and the projection leave them.
    private async Task<Guid> SeedAsync(
        string status,
        DateTimeOffset placedAt,
        Guid? customer = null,
        string cancelReason = "")
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.Orders (
                Id,
                CustomerId,
                Status,
                PlacedAt,
                Currency,
                ShipToLine1,
                ShipToLine2,
                ShipToCity,
                ShipToPostalCode,
                ShipToCountry,
                ShipToApartment,
                ShipToEntryCode,
                ShipToLeaveAtDoor,
                ShipToLatitude,
                ShipToLongitude
            )
            VALUES (
                {0},
                {1},
                {2},
                {3},
                'EUR',
                '1 Rue Exemple',
                'Apt 2',
                'Paris',
                '75001',
                'FR',
                '12',
                '1234#',
                1,
                48.860611,
                2.337644
            );

            INSERT INTO ordering.OrderSummaries (
                OrderId,
                CustomerId,
                Status,
                TotalAmount,
                Currency,
                LineCount,
                Products,
                PlacedAt,
                UpdatedAt,
                CancelReason
            )
            VALUES ({0}, {1}, {2}, 12.5, 'EUR', 2, N'[]', {3}, DATEADD(MINUTE, 1, {3}), NULLIF({4}, ''));
            """,
            order,
            customer ?? Buyer,
            status,
            placedAt,
            cancelReason);

        return order;
    }

    private Task FlagAsync(Guid order, string reason, DateTimeOffset raisedAt) =>
        fixture.ExecuteAsync(
            "INSERT INTO ordering.OrderReviews (OrderId, Reason, RaisedAt) VALUES ({0}, {1}, {2})",
            order,
            reason,
            raisedAt);

    private async Task<Guid[]> IdsAsync(string query) => [.. (await ListAsync(query)).Items.Select(o => o.OrderId)];

    private async Task<string> BodyAsync(string permissions)
    {
        HttpResponseMessage response = await GetAsync("", permissions);

        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    private async Task<CursorPage<StaffOrderDto>> ListAsync(
        string query,
        string permissions = OrderingPermissions.List)
    {
        HttpResponseMessage response = await GetAsync(query, permissions);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<CursorPage<StaffOrderDto>>(
            TestContext.Current.CancellationToken))!;
    }

    private Task<HttpResponseMessage> GetAsync(string query, string? permissions)
    {
        HttpClient client = fixture.Factory.CreateClient();
        if (permissions is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Staff.ToString());
            client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        return client.GetAsync($"/v1/orders{query}", TestContext.Current.CancellationToken);
    }
}
