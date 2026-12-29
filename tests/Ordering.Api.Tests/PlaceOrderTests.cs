using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Ordering.Application;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.QuoteOrder;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§6.4's slice end to end against a real database, over HTTP because it binds a subject (§12.4).</summary>
/// <remarks>
/// Prices are seeded straight into the read model, which has no aggregate a raw INSERT could drift from (§12.4).
/// </remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class PlaceOrderTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Caller = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>The largest amount recorded, a hundredth below the ceiling since <c>Money.Of</c> rounds.</summary>
    private static readonly decimal LargestStorableAmount = OrderAmounts.Ceiling - 0.01m;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_order_with_no_priced_products_is_refused_as_a_rule_not_a_bad_request()
    {
        // No row, no price, no order (§6.6); 422 rather than 400, since the request itself was well-formed.
        Guid product = Guid.CreateVersion7();

        HttpResponseMessage response = await PlaceAsync(product);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        await ShouldRefuseAsync(response, "order.products_unavailable", product);
    }

    [Fact]
    public async Task A_priced_product_commits_an_order_at_the_projected_price()
    {
        // The price comes off the projection and never off the request.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");

        HttpResponseMessage response = await PlaceAsync(product, quantity: 2);

        // 200 rather than 201: ToHttpResult maps a successful Result<T> to Results.Ok (§10.5).
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await IdOfAsync(response);

        // The handler never called SaveChanges, so a committed row is the transaction behaviour's half (§6.3).
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = UnitPriceAmount FROM ordering.OrderLines WHERE OrderId = {0}",
            id))
            .ShouldBe(19.99m);

        (await fixture.ScalarAsync<decimal>("SELECT Value = Quantity FROM ordering.OrderLines WHERE OrderId = {0}", id))
            .ShouldBe(2);

        (await fixture.ScalarAsync<string>("SELECT Value = Status FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe("AwaitingStock", "stored by name, never by number (§7.2)");
    }

    [Fact]
    public async Task A_line_that_names_its_location_keeps_it_and_says_so_on_the_wire()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");
        var location = Guid.CreateVersion7();

        Guid id = await IdOfAsync(await PlaceAsync(product, location: location));

        (await fixture.ScalarAsync<Guid>(
                "SELECT Value = LocationId FROM ordering.OrderLines WHERE OrderId = {0}",
                id))
            .ShouldBe(location);
        var row = (await fixture.OutboxAsync())
            .Single(r => r.MessageType.Contains(nameof(OrderPlaced), StringComparison.Ordinal)
                && r.Lane == OutboxLane.Broker);
        row.Payload.ShouldContain(location.ToString());
    }

    /// <summary>For longer than a day, which a time column could not store.</summary>
    [Fact]
    public async Task An_order_placed_with_the_hold_on_stores_until_when_and_says_so_on_the_wire()
    {
        await using WebApplicationFactory<Program> host = fixture.DeriveHost(builder => builder
            .UseSetting("Ordering:PriceHold:Enabled", "true")
            .UseSetting("Ordering:PriceHold:DefaultWindow", "1.06:00:00")
            .UseSetting("Ordering:PriceHold:OverallLimit", "2.00:00:00"));
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");

        HttpResponseMessage response = await PlaceAsync(product, host: host);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await IdOfAsync(response);
        DateTimeOffset placedAt = await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = PlacedAt FROM ordering.Orders WHERE Id = {0}",
            id);
        (await fixture.ScalarAsync<long>("SELECT Value = PriceWindow FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe(TimeSpan.FromHours(30).Ticks);
        (await fixture.ScalarAsync<int>("SELECT Value = PaymentAttempt FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe(1);
        DateTimeOffset heldUntil = await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = PriceHeldUntil FROM ordering.Orders WHERE Id = {0}",
            id);
        DateTimeOffset limit = await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = PriceLimit FROM ordering.Orders WHERE Id = {0}",
            id);
        heldUntil.ShouldBe(placedAt.AddHours(30));
        limit.ShouldBe(placedAt.AddDays(2));

        JsonElement placed = await PlacedOnTheWireAsync();
        placed.GetProperty("PriceHeldUntil").GetDateTimeOffset().ShouldBe(heldUntil);
        placed.GetProperty("PriceLimit").GetDateTimeOffset().ShouldBe(limit);
    }

    [Fact]
    public async Task An_order_placed_with_the_hold_off_stores_no_deadline_and_publishes_none()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*) FROM ordering.Orders
            WHERE Id = {0} AND PriceHeldUntil IS NULL AND PriceWindow IS NULL AND PriceLimit IS NULL
                AND PaymentAttempt = 1
            """,
            id))
            .ShouldBe(1);
        JsonElement placed = await PlacedOnTheWireAsync();
        foreach (string absent in new[] { "PriceHeldUntil", "PriceLimit" })
        {
            if (placed.TryGetProperty(absent, out JsonElement value))
                value.ValueKind.ShouldBe(JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task The_payment_channel_asked_for_is_said_on_the_wire()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");

        (await PlaceAsync(product, channel: "cash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await PlacedOnTheWireAsync()).GetProperty("PaymentChannel").GetString().ShouldBe("cash");
    }

    private async Task<JsonElement> PlacedOnTheWireAsync() =>
        JsonSerializer.Deserialize<JsonElement>(
            (await fixture.OutboxAsync())
                .Single(r => r.MessageType.Contains(nameof(OrderPlaced), StringComparison.Ordinal)
                    && r.Lane == OutboxLane.Broker)
                .Payload);

    [Theory]
    [InlineData(null, "Ask")]
    [InlineData("ask", "Ask")]
    [InlineData("allow", "Allow")]
    [InlineData("refuse", "Refuse")]
    public async Task The_order_keeps_what_the_customer_said_of_a_substitute(string? code, string stored)
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");

        HttpResponseMessage response = await PlaceAsync(product, substitution: code);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = Substitution FROM ordering.Orders WHERE Id = {0}",
            await IdOfAsync(response)))
            .ShouldBe(stored);
    }

    [Fact]
    public async Task An_unknown_substitution_policy_is_a_400_and_places_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");

        (await PlaceAsync(product, substitution: "never")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders")).ShouldBe(0);
    }

    [Fact]
    public async Task The_addresss_delivery_details_are_stored_with_it()
    {
        // ADR-286: what a saved address prefills reaches the order's row rather than being dropped at the edge.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");
        AddressDto address = new(
            "1 Test Street",
            null,
            "Almaty",
            "050000",
            "KZ",
            Apartment: " 12 ",
            Entrance: "B",
            Floor: "ground",
            EntryCode: "1234#",
            CourierComment: "Ring twice",
            LeaveAtDoor: true,
            Latitude: 43.238949m,
            Longitude: 76.889701m);

        HttpResponseMessage response = await PlaceAsync(product, address: address);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await IdOfAsync(response);
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.Orders
            WHERE Id = {0}
                AND ShipToApartment = '12'
                AND ShipToEntrance = 'B'
                AND ShipToFloor = 'ground'
                AND ShipToEntryCode = '1234#'
                AND ShipToCourierComment = 'Ring twice'
                AND ShipToLeaveAtDoor = 1
                AND ShipToLatitude = 43.238949
                AND ShipToLongitude = 76.889701
            """,
            id)).ShouldBe(1, "each detail is stored, trimmed as the address's own parts are");
    }

    [Fact]
    public async Task An_address_without_details_stores_none()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.Orders
            WHERE Id = {0}
                AND ShipToApartment IS NULL
                AND ShipToEntryCode IS NULL
                AND ShipToCourierComment IS NULL
                AND ShipToLeaveAtDoor = 0
                AND ShipToLatitude IS NULL
                AND ShipToLongitude IS NULL
            """,
            id)).ShouldBe(1);
    }

    [Theory]
    [InlineData("JPY", 1500, 3000)]
    [InlineData("KWD", 1.234, 2.468)]
    public async Task A_price_keeps_its_currencys_exponent_into_the_line_and_onto_the_wire(
        string currency,
        decimal price,
        decimal total)
    {
        // ADR-067: the projected price is read through Money.Of, so two places would cut a fils off every line.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, price, currency);

        HttpResponseMessage response = await PlaceAsync(product, quantity: 2, currency: currency);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await IdOfAsync(response);

        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = UnitPriceAmount FROM ordering.OrderLines WHERE OrderId = {0}",
            id))
            .ShouldBe(price);

        // The Broker row is OrderPlaced, the contract every other service reads the total from.
        OutboxMessage placed = (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .ShouldHaveSingleItem();

        using JsonDocument payload = JsonDocument.Parse(placed.Payload);
        payload.RootElement.GetProperty(nameof(OrderPlaced.TotalAmount)).GetDecimal().ShouldBe(total);
    }

    [Fact]
    public async Task A_measured_product_is_ordered_in_its_steps_and_its_unit_reaches_the_line_and_the_wire()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 12.40m, "EUR");
        await SeedUnitAsync(product, "KGM", 0.25m);

        HttpResponseMessage response = await PlaceAsync(product, quantity: 1.75m);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await IdOfAsync(response);
        (await fixture.ScalarAsync<string>("SELECT Value = Unit FROM ordering.OrderLines WHERE OrderId = {0}", id))
            .ShouldBe("KGM");

        OutboxMessage placed = (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .ShouldHaveSingleItem();
        using JsonDocument payload = JsonDocument.Parse(placed.Payload);
        JsonElement line = payload.RootElement.GetProperty(nameof(OrderPlaced.Lines))[0];
        line.GetProperty(nameof(PlacedLine.Unit)).GetString().ShouldBe("KGM");
        line.GetProperty(nameof(PlacedLine.Quantity)).GetDecimal().ShouldBe(1.75m);
        // 12.40 times 1.75 is 21.70 exactly, so the total is LineAmount's and not a rounding accident.
        payload.RootElement.GetProperty(nameof(OrderPlaced.TotalAmount)).GetDecimal().ShouldBe(21.70m);
    }

    [Fact]
    public async Task A_line_with_a_tolerance_stores_its_bound_and_the_order_publishes_the_amount_to_authorise()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 12.40m, "EUR");
        await SeedUnitAsync(product, "KGM", 0.25m, tolerance: 0.1m);

        HttpResponseMessage response = await PlaceAsync(product, quantity: 1.75m);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await IdOfAsync(response);
        // 1.75 raised by a tenth is 1.925, within the unit's three places; 12.40 times it is 23.87 half to even.
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = UpperBound FROM ordering.OrderLines WHERE OrderId = {0}",
            id))
            .ShouldBe(1.925m);
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = AuthorisationAmount FROM ordering.Orders WHERE Id = {0}",
            id))
            .ShouldBe(23.87m);

        OutboxMessage placed = (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .ShouldHaveSingleItem();
        using JsonDocument payload = JsonDocument.Parse(placed.Payload);
        payload.RootElement.GetProperty(nameof(OrderPlaced.TotalAmount)).GetDecimal().ShouldBe(21.70m);
        payload.RootElement.GetProperty(nameof(OrderPlaced.AuthorisationAmount)).GetDecimal().ShouldBe(23.87m);
    }

    [Fact]
    public async Task An_order_whose_bound_passes_the_ceiling_is_refused_though_its_total_would_not()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, OrderAmounts.Ceiling / 2m, "EUR");
        await SeedUnitAsync(product, "KGM", 0.5m, tolerance: 1m);

        HttpResponseMessage response = await PlaceAsync(product, quantity: 1m);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "the bound is twice the total (ADR-315)");
    }

    [Theory]
    [InlineData("1.1")]
    [InlineData("0.3")]
    public async Task A_quantity_off_the_products_step_is_refused_as_a_rule(string quantity)
    {
        // 422, not 400: the request is well-formed, and only the projection holds the step (ADR-311).
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 12.40m, "EUR");
        await SeedUnitAsync(product, "KGM", 0.25m);

        HttpResponseMessage response =
            await PlaceAsync(product, quantity: decimal.Parse(quantity, CultureInfo.InvariantCulture));

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        await ShouldRefuseAsync(response, "order.quantity_off_step", product);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders")).ShouldBe(0);
    }

    [Fact]
    public async Task A_quantity_too_small_to_cost_a_minor_unit_is_refused_and_a_free_product_is_not()
    {
        // 0.004 kg at 1.00 is 0.004, which rounds to nothing: the gram would be sold for nothing (ADR-311).
        Guid priced = Guid.CreateVersion7();
        await SeedPriceAsync(priced, 1m, "EUR");
        await SeedUnitAsync(priced, "KGM", 0.001m);
        Guid free = Guid.CreateVersion7();
        await SeedPriceAsync(free, 0m, "EUR");

        HttpResponseMessage refused = await PlaceAsync(priced, quantity: 0.004m);
        HttpResponseMessage placed = await PlaceAsync(free);

        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        await ShouldRefuseAsync(refused, "order.quantity_below_minor_unit", priced);
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, "a product priced at nothing is free, not rounded away");
    }

    [Fact]
    public async Task A_product_with_no_unit_row_is_a_piece_and_refuses_a_fraction()
    {
        // Every product published before the unit table was, whose publication wrote no row (ADR-311).
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");

        HttpResponseMessage response = await PlaceAsync(product, quantity: 1.5m);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task The_order_is_attributed_to_the_caller_and_not_to_anything_in_the_request()
    {
        // §11.4's subject rule: the command carries no CustomerId, so the owner is the request's principal.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<Guid>("SELECT Value = CustomerId FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe(Caller);
    }

    [Fact]
    public async Task An_order_placed_after_an_erasure_keeps_the_request_and_publishes_it_with_the_fact()
    {
        // ADR-099: the holders cannot tell this order from the one the erasure was for, so the order says so.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");
        Guid request = Guid.CreateVersion7();
        Guid otherRequest = Guid.CreateVersion7();
        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
        await RecordErasureAsync(request, Caller);
        await RecordErasureAsync(otherRequest, Guid.CreateVersion7());

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<string>("SELECT Value = ErasedUnder FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe($"[\"{request}\"]");

        OutboxMessage placed = (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .ShouldHaveSingleItem();
        using JsonDocument payload = JsonDocument.Parse(placed.Payload);
        payload.RootElement.GetProperty(nameof(OrderPlaced.ErasedUnder))
            .EnumerateArray()
            .Select(e => e.GetGuid())
            .ShouldBe([request]);

        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
    }

    [Fact]
    public async Task An_order_by_a_customer_nobody_erased_carries_no_request()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");
        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
        await RecordErasureAsync(Guid.CreateVersion7(), Guid.CreateVersion7());

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<string>("SELECT Value = ErasedUnder FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe("[]");

        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
    }

    [Fact]
    public async Task An_order_placed_after_a_request_closed_long_before_does_not_carry_it()
    {
        // Closed, so the owner had anonymised the customer before this placement read from it (ADR-139).
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");
        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
        await RecordErasureAsync(
            Guid.CreateVersion7(),
            Caller,
            closedAgo: PersonalDataErasure.ClockMargin + TimeSpan.FromHours(1));

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<string>("SELECT Value = ErasedUnder FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe("[]");

        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
    }

    [Fact]
    public async Task An_order_placed_after_a_request_closed_inside_the_margin_still_carries_it()
    {
        // The margin is what covers the owner's, Ordering's and Privacy's clocks disagreeing (ADR-139).
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");
        Guid request = Guid.CreateVersion7();
        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
        await RecordErasureAsync(request, Caller, closedAgo: PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));

        Guid id = await IdOfAsync(await PlaceAsync(product));

        (await fixture.ScalarAsync<string>("SELECT Value = ErasedUnder FROM ordering.Orders WHERE Id = {0}", id))
            .ShouldBe($"[\"{request}\"]");

        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
    }

    /// <summary>The audit row a holder writes; closed <paramref name="closedAgo"/> before now when Privacy's close
    /// has reached it.</summary>
    private async Task RecordErasureAsync(Guid request, Guid subject, TimeSpan? closedAgo = null) =>
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt, ClosedAt)
            VALUES ({0}, {1}, 0, SYSDATETIMEOFFSET(),
                CASE WHEN {2} < 0 THEN NULL ELSE DATEADD(second, -{2}, SYSDATETIMEOFFSET()) END);
            """,
            request,
            PersonalDataErasure.HashSubject(request, subject),
            closedAgo is { } ago ? (int)ago.TotalSeconds : -1);

    [Fact]
    public async Task A_price_in_another_currency_does_not_satisfy_the_order()
    {
        // The projection is keyed by (ProductId, Currency), so a USD price does not match on the id alone.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "USD");

        (await PlaceAsync(product)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task An_order_past_the_money_columns_ceiling_is_refused_rather_than_placed()
    {
        // Refused before the aggregate exists, since after it OrderPlaced is out and every consumer storing the
        // total would fail on an order already in flight.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, LargestStorableAmount, "EUR");

        HttpResponseMessage response = await PlaceAsync(product, quantity: OrderLimits.MaxQuantity);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task An_order_whose_total_is_exactly_the_ceiling_is_refused()
    {
        // The ceiling is the first amount a money column cannot hold, so a bound written with > would let it in.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, OrderAmounts.Ceiling / 2m, "EUR");

        HttpResponseMessage response = await PlaceAsync(product, quantity: 2);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task An_order_whose_total_the_money_columns_still_hold_is_placed()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, LargestStorableAmount, "EUR");

        HttpResponseMessage response = await PlaceAsync(product);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_unavailable_product_is_not_orderable_though_its_price_is_known()
    {
        // IsAvailable is the reader's filter rather than a deletion, so the price survives unpublishing.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR", available: false);

        (await PlaceAsync(product)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    /// <summary>
    /// Under a case-sensitive collation, the one configuration where <c>ProjectedPriceReader</c>'s normalisation
    /// matters; altered only while the collection runs its tests serially, and restored in a <c>finally</c>.
    /// </summary>
    [Fact]
    public async Task A_lower_case_currency_prices_under_a_case_sensitive_collation()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 19.99m, "EUR");

        // Read rather than assumed, so the restore returns the column to the state it was in.
        string original = await CurrencyCollationAsync();

        await SetCurrencyCollationAsync("Latin1_General_CS_AS");

        try
        {
            HttpResponseMessage response = await PlaceAsync(product, currency: "eur");

            // Without the normalisation the lookup misses and this is a 422.
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            await SetCurrencyCollationAsync(original);
        }
    }

    /// <summary>The collation <c>Currency</c> currently carries.</summary>
    private Task<string> CurrencyCollationAsync() =>
        fixture.ScalarAsync<string>(
            // Value, and no terminator: SqlQueryRaw wraps this as a subquery and reads one column by that name.
            """
            SELECT Value = collation_name
            FROM sys.columns
            WHERE object_id = OBJECT_ID('ordering.ProductPrices')
                AND name = 'Currency'
            """);

    [Fact]
    public async Task One_command_id_carrying_a_second_basket_is_refused_and_one_order_exists()
    {
        // ADR-057 through the registered pipeline and a real Redis: a 200 here would carry the first basket's
        // order id and tell the caller the second basket was placed.
        Guid desk = Guid.CreateVersion7();
        Guid lamp = Guid.CreateVersion7();
        await SeedPriceAsync(desk, 19.99m, "EUR");
        await SeedPriceAsync(lamp, 5m, "EUR");
        Guid commandId = Guid.CreateVersion7();

        HttpResponseMessage first = await PlaceAsync(desk, quantity: 2, commandId: commandId);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);

        // The same basket again is the retry ADR-057 must still answer, bound through the real binder.
        HttpResponseMessage retry = await PlaceAsync(desk, quantity: 2, commandId: commandId);

        retry.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await retry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldBe(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        HttpResponseMessage second = await PlaceAsync(lamp, commandId: commandId);

        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        using JsonDocument problem = JsonDocument.Parse(
            await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        problem.RootElement.GetProperty("code").GetString().ShouldBe("command.id_reused");

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders"))
            .ShouldBe(1, "the second basket never reached the handler");
    }

    [Fact]
    public async Task A_malformed_request_is_a_400_before_the_domain_sees_it()
    {
        // ValidationBehavior's half, translated by §10.5's handler.
        HttpClient client = Authenticated();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/v1/orders",
            new PlaceOrderCommand(
                Guid.CreateVersion7(),
                [],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EURO"),
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_command_id_claimed_by_one_customer_does_not_replay_to_another()
    {
        // §12's disclosure case through the host: the subject the key is scoped by is bound from the principal by
        // the real pipeline, which the behaviour's own unit tests stand in for.
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 5m, "EUR");
        Guid commandId = Guid.CreateVersion7();
        Guid other = Guid.Parse("44444444-4444-4444-4444-444444444444");

        HttpResponseMessage mine = await PlaceAsync(product, commandId: commandId);
        HttpResponseMessage theirs = await PlaceAsync(product, commandId: commandId, caller: other);
        HttpResponseMessage mineAgain = await PlaceAsync(product, commandId: commandId);

        mine.StatusCode.ShouldBe(HttpStatusCode.OK);
        theirs.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid first = await IdOfAsync(mine);

        // Different orders, not two successes: an unscoped key answers the second caller with the first's id.
        (await IdOfAsync(theirs)).ShouldNotBe(first, "another customer's command id must not replay this order");

        // The replay is what says the varying segment is the subject, not anything else that differs per request.
        (await IdOfAsync(mineAgain)).ShouldBe(first);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders")).ShouldBe(2);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.Orders WHERE CustomerId = {0}",
            other))
            .ShouldBe(1, "the second order is the second caller's own");
    }

    [Fact]
    public async Task A_quote_answers_what_the_order_then_costs_and_places_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 10m, "EUR");
        await SeedUnitAsync(product, "KGM", step: 0.1m, tolerance: 0.1m);
        PlaceOrderItem[] items = [new(product, 1.5m)];
        AddressDto address = new("1 Test Street", null, "Almaty", "050000", "KZ");

        HttpResponseMessage response = await Authenticated().PostAsJsonAsync(
            "/v1/orders/quote",
            new QuoteOrderQuery(items, address, "EUR", Tip: 2m),
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        OrderQuote quote =
            (await response.Content.ReadFromJsonAsync<OrderQuote>(TestContext.Current.CancellationToken))
                .ShouldNotBeNull();
        quote.Total.ShouldBe(17m);
        quote.UpperBound.ShouldBe(18.5m);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders")).ShouldBe(0);
        (await fixture.OutboxAsync()).ShouldBeEmpty("a quote is no order, so nothing hears of one");

        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            items,
            address,
            "EUR",
            Tip: 2m,
            QuotedTotal: quote.Total - 0.01m,
            QuotedUpperBound: quote.UpperBound);
        HttpResponseMessage refused = await Authenticated().PostAsJsonAsync(
            "/v1/orders",
            command,
            TestContext.Current.CancellationToken);
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("order.total_changed");

        // Under the same id: a refusal holds no key, so the client sends the figures it has now agreed (§8.5).
        HttpResponseMessage placed = await Authenticated().PostAsJsonAsync(
            "/v1/orders",
            command with { QuotedTotal = quote.Total },
            TestContext.Current.CancellationToken);
        placed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = Amount FROM ordering.OrderCharges WHERE OrderId = {0} AND Kind = 'tip'",
            await IdOfAsync(placed))).ShouldBe(2m);
    }

    [Fact]
    public async Task A_quote_takes_the_permission_placing_the_order_takes()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Caller.ToString());

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/v1/orders/quote",
            new QuoteOrderQuery(
                [new PlaceOrderItem(Guid.CreateVersion7(), 1m)],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EUR"),
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_quote_answers_a_caller_whose_subject_is_no_guid()
    {
        Guid product = Guid.CreateVersion7();
        await SeedPriceAsync(product, 10m, "EUR");
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "not-a-guid");
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, "orders:write");

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/v1/orders/quote",
            new QuoteOrderQuery(
                [new PlaceOrderItem(product, 1m)],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EUR"),
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, "a read never answers such a subject with a 500 (§11.4)");
    }

    private HttpClient Authenticated(Guid? caller = null, WebApplicationFactory<Program>? host = null)
    {
        HttpClient client = (host ?? fixture.Factory).CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, (caller ?? Caller).ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        return client;
    }

    /// <summary>A fresh <c>CommandId</c> unless the test pins one, since a repeated id is a retry (§8.5).</summary>
    private Task<HttpResponseMessage> PlaceAsync(
        Guid product,
        decimal quantity = 1,
        string currency = "EUR",
        Guid? commandId = null,
        Guid? caller = null,
        AddressDto? address = null,
        string? substitution = null,
        Guid? location = null,
        string? channel = null,
        WebApplicationFactory<Program>? host = null) =>
        Authenticated(caller, host).PostAsJsonAsync(
            "/v1/orders",
            new PlaceOrderCommand(
                commandId ?? Guid.CreateVersion7(),
                [new PlaceOrderItem(product, quantity, location)],
                address ?? new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                currency,
                substitution,
                PaymentChannel: channel),
            TestContext.Current.CancellationToken);

    /// <summary>
    /// Re-declares <c>Currency</c> in full with the named collation, around the primary key SQL Server will not
    /// let it change under; the name is interpolated because no parameter is accepted there.
    /// </summary>
    private async Task SetCurrencyCollationAsync(string collation)
    {
        await fixture.ExecuteAsync("ALTER TABLE ordering.ProductPrices DROP CONSTRAINT PK_ProductPrices;");
        await fixture.ExecuteAsync(
            $"ALTER TABLE ordering.ProductPrices ALTER COLUMN Currency char(3) COLLATE {collation} NOT NULL;");
        await fixture.ExecuteAsync(
            """
            ALTER TABLE ordering.ProductPrices
            ADD CONSTRAINT PK_ProductPrices PRIMARY KEY (ProductId, Currency);
            """);
    }

    /// <summary>The refusal as a client reads it: a code, and the product under a member of its own (§10.5).</summary>
    private static async Task ShouldRefuseAsync(HttpResponseMessage response, string code, Guid product)
    {
        JsonElement problem =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        problem.GetProperty("code").GetString().ShouldBe(code);
        problem.GetProperty("products").EnumerateArray().Select(p => p.GetGuid()).ShouldBe([product]);
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

    private Task SeedUnitAsync(Guid product, string unit, decimal step, decimal tolerance = 0m) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductUnits (ProductId, Unit, QuantityStep, QuantityTolerance)
            VALUES ({0}, {1}, {2}, {3});
            """,
            product,
            unit,
            step,
            tolerance);

    private Task SeedPriceAsync(Guid product, decimal amount, string currency, bool available = true) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, {1}, {2}, {3}, SYSDATETIMEOFFSET());
            """,
            product,
            currency,
            amount,
            available);
}
