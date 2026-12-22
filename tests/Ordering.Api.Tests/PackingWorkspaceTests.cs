using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Domain;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Api.Endpoints;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.Packing.FindPackingProducts;
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Application.Orders.Packing.GetPackingQueue;
using Ordering.Application.Orders.Packing.SetLineBatches;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The packing workspace over HTTP and a real database: the permission on each route, the claim on each
/// command, and nothing of the customer's in what it shows (ADR-330).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PackingWorkspaceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Alice = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly Guid Bob = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly Guid Buyer = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private static readonly DateTimeOffset Placed = DateTimeOffset.UtcNow.AddHours(-1);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("GET", "/orders")]
    [InlineData("GET", "/orders/{id}")]
    [InlineData("POST", "/orders/{id}/claim")]
    [InlineData("DELETE", "/orders/{id}/claim")]
    [InlineData("POST", "/orders/{id}/amendments")]
    [InlineData("PUT", "/orders/{id}/lines/{id}/batches")]
    [InlineData("POST", "/orders/{id}/packed")]
    [InlineData("DELETE", "/orders/{id}/proposals/{id}")]
    [InlineData("GET", "/products")]
    public async Task Every_route_refuses_a_caller_without_the_permission_and_one_who_is_nobody(
        string method,
        string route)
    {
        Order order = await SeedAsync();
        string path = route.Replace("{id}", order.Id.Value.ToString(), StringComparison.Ordinal);

        HttpResponseMessage another = await SendToAsync(
            method,
            path,
            Alice,
            "orders:write orders:cancel orders:admin orders:list orders:saga-read orders:personal-data");
        HttpResponseMessage nobody = await SendToAsync(method, path, subject: null);

        another.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        nobody.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ReadAsync(order)).PackerAt(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(30)).ShouldBeNull();
    }

    [Fact]
    public async Task A_packer_claims_amends_and_packs_an_order()
    {
        Order order = await SeedAsync();

        (await ClaimAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await AmendAsync(order, Alice, 1.9m)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        PackingOrder shown = await ShowAsync(order, Alice);
        shown.ClaimedBy.ShouldBe("caller");
        shown.Revision.ShouldBe(1);
        // 1.9 kg at 4.00 and three loaves at 2.50, against two kilograms' bound of 2.2 and the loaves'.
        shown.Total.ShouldBe(15.10m);
        shown.HeldAmount.ShouldBe(16.30m);
        shown.Currency.ShouldBe("EUR");
        PackingLine apples = shown.Lines.Single(l => l.Unit == "KGM");
        apples.LineId.ShouldBe(order.Lines[0].Id.Value);
        apples.ProductId.ShouldBe(order.Lines[0].ProductId.Value);
        apples.OrderedQuantity.ShouldBe(2m);
        apples.Quantity.ShouldBe(1.9m);
        apples.UpperBound.ShouldBe(2.2m);
        apples.QuantityStep.ShouldBe(0.1m);
        apples.ProductName.ShouldBe("Apples");
        PackingLine loaves = shown.Lines.Single(l => l.Unit != "KGM");
        loaves.QuantityStep.ShouldBeNull("nothing was published for it here");
        loaves.ProductName.ShouldBeNull("nor was its name");

        (await PackAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PackAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent, "a retry finds it packed");

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Packed);
        (await QueueAsync(Alice)).Items.ShouldBeEmpty();
        (await SendAsync("GET", $"/{order.Id.Value}", Alice)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_packer_replaces_a_line_where_the_customer_allowed_it()
    {
        Order order = await SeedAsync(substitution: SubstitutionPolicy.Allow);
        Guid wheat = await ProductAsync("Wheat bread", 2.40m, "EUR");
        Guid loaves = order.Lines[1].Id.Value;
        await ClaimAsync(order, Alice);

        (await AddAsync(order, Alice, new AddedProduct(wheat, 3m, loaves)))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        PackingOrder shown = await ShowAsync(order, Alice);
        shown.Substitution.ShouldBe("allow");
        shown.Total.ShouldBe(15.20m);
        shown.HeldAmount.ShouldBe(16.30m);
        shown.Lines.Count.ShouldBe(3);
        shown.Lines.Single(l => l.LineId == loaves).Quantity.ShouldBe(0m);
        PackingLine added = shown.Lines.Single(l => l.ProductId == wheat);
        added.ProductName.ShouldBe("Wheat bread");
        added.OrderedQuantity.ShouldBe(0m);
        added.Quantity.ShouldBe(3m);
        added.UpperBound.ShouldBe(3m);
        added.ReplacesLineId.ShouldBe(loaves);
        shown.Lines.Count(l => l.ReplacesLineId is not null).ShouldBe(1);

        (await PackAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReadAsync(order)).Total.ShouldBe(Money.Of(15.20m, "EUR"));
    }

    [Fact]
    public async Task A_packer_reads_each_lines_location_and_names_one_for_an_addition()
    {
        LocationId near = new(Guid.CreateVersion7());
        LocationId far = new(Guid.CreateVersion7());
        Order order = await SeedAsync(
            substitution: SubstitutionPolicy.Allow,
            locations: (near, far));
        Guid wheat = await ProductAsync("Wheat bread", 0.40m, "EUR");
        await ClaimAsync(order, Alice);
        PackingOrder shown = await ShowAsync(order, Alice);
        shown.Lines.Select(l => l.LocationId).ShouldBe([near.Value, far.Value], ignoreOrder: true);

        await RefusedAsync(
            await AddAsync(order, Alice, new AddedProduct(wheat, 1m)),
            OrderErrors.AmendmentRefused(""));
        (await AddAsync(order, Alice, new AddedProduct(wheat, 1m, LocationId: far.Value)))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ShowAsync(order, Alice)).Lines.Single(l => l.ProductId == wheat).LocationId.ShouldBe(far.Value);
    }

    [Fact]
    public async Task A_packer_says_which_batches_a_line_came_from_until_the_order_is_packed()
    {
        Order order = await SeedAsync();
        Guid loaves = order.Lines[1].Id.Value;
        await ClaimAsync(order, Alice);
        await AgeClaimAsync(order, minutes: 20);
        DateTimeOffset? before = (await ShowAsync(order, Alice)).ClaimLapsesAt;

        (await BatchesAsync(order, Alice, loaves, new TakenBatch("A", 3m)))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (int _ in Enumerable.Range(0, 2))
        {
            (await BatchesAsync(order, Alice, loaves, new TakenBatch("A", 1m), new TakenBatch("B", 2m)))
                .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        PackingOrder shown = await ShowAsync(order, Alice);
        shown.Lines.Single(l => l.LineId == loaves).Batches.ShouldBe([new("A", 1m), new("B", 2m)]);
        shown.Lines.Single(l => l.LineId != loaves).Batches.ShouldBeEmpty();
        shown.Revision.ShouldBe(0, "it is no amendment");
        shown.ClaimLapsesAt!.Value.ShouldBeGreaterThan(before!.Value, "the packer is still at work");

        (await PackAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(await BatchesAsync(order, Alice, loaves), OrderErrors.NotPackable);
        (await ReadAsync(order)).Lines.Single(l => l.Id.Value == loaves).Batches.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Batches_are_refused_without_the_claim_for_no_such_line_and_for_more_than_it_holds()
    {
        Order order = await SeedAsync();
        Guid loaves = order.Lines[1].Id.Value;
        TakenBatch one = new("A", 1m);

        await RefusedAsync(await BatchesAsync(order, Alice, loaves, one), OrderErrors.NotClaimed);
        await ClaimAsync(order, Alice);
        await RefusedAsync(await BatchesAsync(order, Bob, loaves, one), OrderErrors.ClaimedByAnother);
        await RefusedAsync(
            await BatchesAsync(order, Alice, loaves, one with { Quantity = 4m }),
            OrderErrors.BatchesRefused(""));
        (await BatchesAsync(order, Alice, Guid.CreateVersion7(), one)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await ShowAsync(order, Alice)).Lines.ShouldAllBe(l => l.Batches.Count == 0);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"batches":[null]}""")]
    [InlineData("""{"batches":[{"quantity":1}]}""")]
    [InlineData("""{"batches":[{"code":"A"}]}""")]
    [InlineData("""{"batches":[{"code":" ","quantity":1}]}""")]
    public async Task Batches_of_the_wrong_shape_are_a_400(string body)
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        HttpResponseMessage response = await SendAsync(
            "PUT",
            $"/{order.Id.Value}/lines/{order.Lines[1].Id.Value}/batches",
            Alice,
            body: JsonDocument.Parse(body).RootElement);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task More_batches_than_a_line_may_name_are_a_400()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        TakenBatch[] batches =
        [
            .. Enumerable
                .Range(0, SetLineBatchesValidator.MaxBatches + 1)
                .Select(i => new TakenBatch($"{i}", 0.01m))
        ];

        HttpResponseMessage response = await BatchesAsync(order, Alice, order.Lines[0].Id.Value, batches);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_product_the_customer_refused_is_refused_and_changes_nothing()
    {
        Order order = await SeedAsync(substitution: SubstitutionPolicy.Refuse);
        Guid wheat = await ProductAsync("Wheat bread", 2.40m, "EUR");
        await ClaimAsync(order, Alice);

        (await ShowAsync(order, Alice)).Substitution.ShouldBe("refuse");
        HttpResponseMessage response = await AddAsync(order, Alice, new AddedProduct(wheat, 1m));

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement problem =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe("order.amendment_refused");
        problem.GetProperty("detail").GetString()!.ShouldContain("did not order");
        await UntouchedAsync(order);
    }

    // The default of the column, which answers for a row no release that asks has written.
    [Fact]
    public async Task An_order_nobody_was_asked_about_reads_as_refusing()
    {
        Order order = await SeedAsync(substitution: SubstitutionPolicy.Allow);
        await fixture.ExecuteAsync(
            "UPDATE ordering.Orders SET Substitution = DEFAULT WHERE Id = {0}",
            order.Id.Value);

        (await ShowAsync(order, Alice)).Substitution.ShouldBe("refuse");
        (await ReadAsync(order)).Substitution.ShouldBe(SubstitutionPolicy.Refuse);
    }

    [Fact]
    public async Task A_command_without_the_claim_is_refused_and_changes_nothing()
    {
        Order order = await SeedAsync();

        await RefusedAsync(await AmendAsync(order, Alice, 1.9m), OrderErrors.NotClaimed);
        await RefusedAsync(await PackAsync(order, Alice), OrderErrors.NotClaimed);

        await UntouchedAsync(order);
    }

    [Fact]
    public async Task A_command_under_another_packers_claim_is_refused_and_changes_nothing()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        await RefusedAsync(await ClaimAsync(order, Bob), OrderErrors.ClaimedByAnother);
        await RefusedAsync(await AmendAsync(order, Bob, 1.9m), OrderErrors.ClaimedByAnother);
        await RefusedAsync(await PackAsync(order, Bob), OrderErrors.ClaimedByAnother);
        await RefusedAsync(await ReleaseAsync(order, Bob), OrderErrors.ClaimedByAnother);

        await UntouchedAsync(order);
        (await ShowAsync(order, Alice)).ClaimedBy.ShouldBe("caller");
        (await ShowAsync(order, Bob)).ClaimedBy.ShouldBe("another");
    }

    // Hinted to a filtered index the statement cannot use, SQL Server finds no plan and fails with error 8622.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_queue_can_be_read_from_its_own_filtered_index(bool afterCursor)
    {
        const string table = "FROM ordering.Orders o";
        string sql = GetPackingQueueHandler.Sql(afterCursor);
        sql.Split(table).Length.ShouldBe(2);
        await using SqlConnection connection = new(fixture.ConnectionString);

        await Should.NotThrowAsync(() => connection.QueryAsync(
            sql.Replace(table, table + " WITH (INDEX (IX_Orders_PackingQueue))", StringComparison.Ordinal),
            new
            {
                Take = 1,
                Caller = Alice,
                ClaimedAfter = Placed,
                AfterPlacedAt = Placed,
                AfterId = Guid.Empty
            }));
    }

    [Fact]
    public async Task A_released_claim_is_another_packers_to_take_and_the_release_repeats_harmlessly()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        (await ReleaseAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReleaseAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ClaimAsync(order, Bob)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_lapsed_claim_holds_nothing_until_it_is_taken_again()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);
        await AgeClaimAsync(order, minutes: 31);

        (await ShowAsync(order, Alice)).ClaimedBy.ShouldBeNull();
        (await QueueAsync(Bob)).Items.ShouldHaveSingleItem().ClaimLapsesAt.ShouldBeNull();
        await RefusedAsync(await AmendAsync(order, Alice, 1.9m), OrderErrors.NotClaimed);
        await RefusedAsync(await PackAsync(order, Alice), OrderErrors.NotClaimed);

        (await ClaimAsync(order, Bob)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task An_amendment_runs_the_claim_on_and_its_repeat_needs_none()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);
        await AgeClaimAsync(order, minutes: 29);
        Guid amendment = Guid.CreateVersion7();

        (await AmendAsync(order, Alice, 1.9m, amendment)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await AgeClaimAsync(order, minutes: 5);
        (await ShowAsync(order, Alice)).ClaimedBy.ShouldBe("caller");

        await ReleaseAsync(order, Alice);
        (await AmendAsync(order, Alice, 1.9m, amendment)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReadAsync(order)).Revision.ShouldBe(1);
    }

    [Fact]
    public async Task The_amount_held_and_the_body_are_judged_by_the_server()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        HttpResponseMessage over = await AmendAsync(order, Alice, 2.3m);
        over.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement problem = await over.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe("order.amendment_refused");
        problem.GetProperty("detail").GetString()!.ShouldContain("amount held");

        (await AmendAsync(order, Alice, 1.9m, Guid.Empty)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (object body in new object[]
        {
            new { amendmentId = Guid.NewGuid() },
            new { amendmentId = Guid.NewGuid(), lines = new object?[] { null } },
            new { amendmentId = Guid.NewGuid(), lines = Array.Empty<object>(), added = new object?[] { null } },
            new
            {
                amendmentId = Guid.NewGuid(),
                lines = Array.Empty<object>(),
                added = new[] { new { productId = Guid.NewGuid() } }
            }
        })
        {
            (await SendAsync("POST", $"/{order.Id.Value}/amendments", Alice, body: body))
                .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        await UntouchedAsync(order);
    }

    // Bound as zero, a quantity left out or misspelt would take the line out of the order and answer 204.
    [Fact]
    public async Task A_line_with_no_quantity_is_a_400_naming_it_and_changes_nothing()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        HttpResponseMessage response = await SendAsync(
            "POST",
            $"/{order.Id.Value}/amendments",
            Alice,
            body: new
            {
                amendmentId = Guid.CreateVersion7(),
                lines = new[] { new { lineId = order.Lines[0].Id.Value, quantty = 1.9m } }
            });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonElement problem =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("errors").EnumerateObject().ShouldHaveSingleItem().Name.ShouldContain("Quantity");
        await UntouchedAsync(order);
    }

    [Fact]
    public async Task An_order_not_waiting_to_be_packed_is_in_neither_read_and_takes_no_claim()
    {
        Order waiting = await SeedAsync(confirmed: false);
        Order cancelled = await SeedAsync(change: o =>
            o.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, DateTimeOffset.UtcNow));

        (await QueueAsync(Alice)).Items.ShouldBeEmpty();
        foreach (Order order in new[] { waiting, cancelled })
        {
            (await SendAsync("GET", $"/{order.Id.Value}", Alice)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            await RefusedAsync(await ClaimAsync(order, Alice), OrderErrors.NotClaimable);
            await RefusedAsync(await AmendAsync(order, Alice, 1.9m), OrderErrors.NotAmendable);
            await RefusedAsync(await PackAsync(order, Alice), OrderErrors.NotPackable);
        }

        Guid unknown = Guid.CreateVersion7();
        (await SendAsync("POST", $"/{unknown}/claim", Alice)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync("DELETE", $"/{unknown}/claim", Alice)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync("POST", $"/{unknown}/packed", Alice)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_queue_walks_the_waiting_orders_oldest_first_and_says_whose_each_is()
    {
        // Two at one instant, so the page boundary falls inside the tie.
        Order newest = await SeedAsync(Placed.AddMinutes(10));
        Order first = await SeedAsync(Placed);
        Order second = await SeedAsync(Placed);
        await ClaimAsync(newest, Alice);
        await ClaimAsync(first, Bob);

        List<PackingQueueOrder> walked = [];
        string? cursor = null;
        do
        {
            CursorPage<PackingQueueOrder> page = await QueueAsync(Alice, $"?limit=1&cursor={cursor}");
            walked.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null && walked.Count < 10);

        walked.Count.ShouldBe(3);
        walked[^1].OrderId.ShouldBe(newest.Id.Value);
        walked.Take(2).Select(o => o.OrderId).ShouldBe([first.Id.Value, second.Id.Value], ignoreOrder: true);
        walked[^1].LineCount.ShouldBe(2);
        walked[^1].ClaimedBy.ShouldBe("caller");
        walked[^1].ClaimLapsesAt.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(25));
        walked.Single(o => o.OrderId == first.Id.Value).ClaimedBy.ShouldBe("another");
        walked.Single(o => o.OrderId == second.Id.Value).ClaimedBy.ShouldBeNull();
    }

    [Fact]
    public async Task Neither_read_shows_the_customer_the_address_or_the_other_packer()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Bob);

        foreach (string path in new[] { "", $"/{order.Id.Value}" })
        {
            string body = await (await SendAsync("GET", path, Alice))
                .Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

            body.ShouldContain(order.Id.Value.ToString());
            body.ShouldNotContain(Buyer.ToString());
            body.ShouldNotContain(Bob.ToString());
            foreach (string part in new[] { "1 Rue Exemple", "Apt 2", "Paris", "75001", "1234#", "Ring twice" })
                body.ShouldNotContain(part);
        }
    }

    [Fact]
    public async Task Two_packers_racing_for_one_order_leave_one_holder()
    {
        Order order = await SeedAsync();

        HttpResponseMessage[] answers = await Task.WhenAll(ClaimAsync(order, Alice), ClaimAsync(order, Bob));

        // The loser is refused by the rule, or by the row version where both read the order unclaimed (§10.5).
        answers.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
        answers.Single(r => r.StatusCode != HttpStatusCode.NoContent)
            .StatusCode.ShouldBeOneOf(HttpStatusCode.UnprocessableEntity, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task The_search_finds_what_can_be_ordered_by_every_word_of_its_query_in_any_order()
    {
        Guid rye = await ProductAsync("Rye bread, sliced", 2.50m, "EUR");
        await ProductAsync("Wheat bread", 1.95m, "EUR");
        await ProductAsync("Rye flour", 1.10m, "EUR");
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductUnits (ProductId, Unit, QuantityStep, QuantityTolerance) " +
            "VALUES ({0}, 'KGM', 0.25, 0.1)",
            rye);
        await PriceAsync(rye, 1250m, "JPY");

        PackingProduct found = (await SearchAsync("?query=BREAD%20rye")).Items.ShouldHaveSingleItem();

        found.ProductId.ShouldBe(rye);
        found.Name.ShouldBe("Rye bread, sliced");
        found.Unit.ShouldBe("KGM");
        found.QuantityStep.ShouldBe(0.25m);
        found.Prices.ShouldBe([new PackingPrice(2.50m, "EUR"), new PackingPrice(1250m, "JPY")]);
    }

    [Fact]
    public async Task The_search_finds_a_product_by_the_whole_of_a_barcode_and_by_no_part_of_one()
    {
        Guid rye = await ProductAsync("Rye bread", 2.50m, "EUR");
        Guid sold = await ProductAsync("Sold out bread", 2.50m, "EUR", available: false);
        foreach ((Guid product, string barcode) in new[] { (rye, "4006381333931"), (rye, "aB-1"), (sold, "77") })
        {
            await fixture.ExecuteAsync(
                "INSERT INTO ordering.ProductBarcodes (ProductId, Barcode) VALUES ({0}, {1})",
                product,
                barcode);
        }

        (await SearchAsync("?query=%204006381333931%20")).Items.ShouldHaveSingleItem().ProductId.ShouldBe(rye);
        (await SearchAsync("?query=aB-1")).Items.ShouldHaveSingleItem().ProductId.ShouldBe(rye);
        (await SearchAsync("?query=ab-1")).Items.ShouldBeEmpty("a code is matched as it is written");
        (await SearchAsync("?query=400638133393")).Items.ShouldBeEmpty();
        (await SearchAsync("?query=77")).Items.ShouldBeEmpty("no order could be placed for it");
    }

    [Fact]
    public async Task The_search_leaves_out_what_no_order_could_be_placed_for()
    {
        Guid bread = await ProductAsync("Rye bread", 2.50m, "EUR");
        await PriceAsync(bread, 2.10m, "GBP", available: false);
        await ProductAsync("Withdrawn bread", 2.50m, "EUR", available: false);
        await NameAsync(Guid.CreateVersion7(), "Unpriced bread");
        Guid suspended = await ProductAsync("Suspended bread", 2.50m, "EUR");
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductSuspensions (ProductId, IsSuspended, ChangedAt) VALUES ({0}, 1, {1})",
            suspended,
            Placed);

        PackingProduct found = (await SearchAsync("?query=bread")).Items.ShouldHaveSingleItem();

        found.ProductId.ShouldBe(bread);
        found.Unit.ShouldBe(UnitsOfMeasure.Piece, "a product with no unit row is a piece, as PlaceOrder has it");
        found.QuantityStep.ShouldBe(1m);
        found.Prices.ShouldBe([new PackingPrice(2.50m, "EUR")]);
    }

    [Theory]
    [InlineData("%25", "Milk 3.5%")]
    [InlineData("_", "Milk_powder")]
    [InlineData("[a]", "Milk [a]")]
    [InlineData("%5C", "Milk \\ cream")]
    public async Task A_character_LIKE_gives_a_meaning_is_searched_for_as_itself(string query, string name)
    {
        await ProductAsync("Milk", 1m, "EUR");
        await ProductAsync(name, 1m, "EUR");

        (await SearchAsync($"?query={query}")).Items.ShouldHaveSingleItem().Name.ShouldBe(name);
    }

    // Two of one name, so a page boundary falls inside the tie, and one whose name holds the cursor's separator.
    [Fact]
    public async Task The_search_pages_by_name_and_a_blank_query_walks_everything()
    {
        foreach (string name in new[] { "Milk", "Bread: rye", "Apples", "Milk" })
            await ProductAsync(name, 1m, "EUR");
        Guid priced = await ProductAsync("Cheese", 1m, "EUR");
        await PriceAsync(priced, 1m, "USD");

        List<PackingProduct> walked = [];
        string? cursor = null;
        do
        {
            CursorPage<PackingProduct> page = await SearchAsync($"?query=%20&limit=1&cursor={cursor}");
            walked.Add(page.Items.ShouldHaveSingleItem());
            cursor = page.NextCursor;
        }
        while (cursor is not null && walked.Count < 10);

        walked.Select(p => p.Name).ShouldBe(["Apples", "Bread: rye", "Cheese", "Milk", "Milk"]);
        walked.Select(p => p.ProductId).Distinct().Count().ShouldBe(5);
        (await SearchAsync("?limit=100000&cursor=edited")).Items.Count.ShouldBe(5);
    }

    [Fact]
    public async Task A_query_longer_than_any_name_is_a_400()
    {
        HttpResponseMessage response = await SendToAsync(
            "GET",
            $"/products?query={new string('a', FindPackingProductsValidator.MaxQueryLength + 1)}",
            Alice);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // Apples by the kilogram at 4.00 with a tenth's tolerance, and three loaves at 2.50, for a buyer whose address
    // every read here must keep to itself.
    private async Task<Order> SeedAsync(
        DateTimeOffset? placedAt = null,
        bool confirmed = true,
        Action<Order>? change = null,
        SubstitutionPolicy substitution = SubstitutionPolicy.Ask,
        (LocationId Apples, LocationId Loaves)? locations = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        DateTimeOffset at = placedAt ?? Placed;
        ProductId apples = ProductId.New();
        Order order = Order.Place(
            new CustomerId(Buyer),
            Address.Of(
                "1 Rue Exemple",
                "Apt 2",
                "Paris",
                "75001",
                "FR",
                DeliveryDetails.Of(null, null, null, "1234#", "Ring twice", false, null, null)),
            [
                new(apples, "KGM", 2m, Money.Of(4m, "EUR"), 0.1m),
                new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)
            ],
            "EUR",
            [],
            at,
            substitution);
        if (confirmed)
        {
            order.ConfirmStock(
                at,
                locations is (var first, var loaves)
                    ? new Dictionary<ProductId, LocationId>
                    {
                        [order.Lines[0].ProductId] = first,
                        [order.Lines[1].ProductId] = loaves
                    }
                    : null);
            order.ConfirmPayment(PaymentReference.Of("pay-1"), at);
        }

        change?.Invoke(order);
        order.ClearDomainEvents();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductUnits (ProductId, Unit, QuantityStep, QuantityTolerance) " +
            "VALUES ({0}, 'KGM', 0.1, 0.1)",
            apples.Value);
        await NameAsync(apples.Value, "Apples");

        return order;
    }

    private async Task<Guid> ProductAsync(string name, decimal amount, string currency, bool available = true)
    {
        Guid product = Guid.CreateVersion7();
        await NameAsync(product, name);
        await PriceAsync(product, amount, currency, available);

        return product;
    }

    private Task NameAsync(Guid product, string name) =>
        fixture.ExecuteAsync(
            "INSERT INTO ordering.Products (ProductId, Name, NamedAt) VALUES ({0}, {1}, {2})",
            product,
            name,
            Placed);

    private Task PriceAsync(Guid product, decimal amount, string currency, bool available = true) =>
        fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt) " +
            "VALUES ({0}, {1}, {2}, {3}, {4})",
            product,
            currency,
            amount,
            available,
            Placed);

    private async Task<CursorPage<PackingProduct>> SearchAsync(string query) =>
        await ReadAsync<CursorPage<PackingProduct>>(await SendToAsync("GET", $"/products{query}", Alice));

    private async Task<Order> ReadAsync(Order order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(order.Id, TestContext.Current.CancellationToken))!;
    }

    private Task AgeClaimAsync(Order order, int minutes) =>
        fixture.ExecuteAsync(
            "UPDATE ordering.Orders SET PackingClaimedAt = DATEADD(MINUTE, {1}, PackingClaimedAt) WHERE Id = {0}",
            order.Id.Value,
            -minutes);

    private async Task UntouchedAsync(Order order)
    {
        Order held = await ReadAsync(order);
        held.Status.ShouldBe(OrderStatus.Confirmed);
        held.Revision.ShouldBe(0);
    }

    private static async Task RefusedAsync(HttpResponseMessage response, Error error)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement problem =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe(error.Code);
    }

    private Task<HttpResponseMessage> ClaimAsync(Order order, Guid packer) =>
        SendAsync("POST", $"/{order.Id.Value}/claim", packer);

    private Task<HttpResponseMessage> ReleaseAsync(Order order, Guid packer) =>
        SendAsync("DELETE", $"/{order.Id.Value}/claim", packer);

    private Task<HttpResponseMessage> PackAsync(Order order, Guid packer) =>
        SendAsync("POST", $"/{order.Id.Value}/packed", packer);

    private Task<HttpResponseMessage> AmendAsync(Order order, Guid packer, decimal apples, Guid? amendment = null) =>
        SendAsync(
            "POST",
            $"/{order.Id.Value}/amendments",
            packer,
            body: new AmendOrderRequest(
                amendment ?? Guid.CreateVersion7(),
                [new AmendedQuantity(order.Lines[0].Id.Value, apples)]));

    private Task<HttpResponseMessage> BatchesAsync(
        Order order,
        Guid packer,
        Guid line,
        params TakenBatch[] batches) =>
        SendAsync(
            "PUT",
            $"/{order.Id.Value}/lines/{line}/batches",
            packer,
            body: new SetLineBatchesRequest(batches));

    private Task<HttpResponseMessage> AddAsync(Order order, Guid packer, AddedProduct added) =>
        SendAsync(
            "POST",
            $"/{order.Id.Value}/amendments",
            packer,
            body: new AmendOrderRequest(Guid.CreateVersion7(), [], [added]));

    private async Task<PackingOrder> ShowAsync(Order order, Guid packer) =>
        await ReadAsync<PackingOrder>(await SendAsync("GET", $"/{order.Id.Value}", packer));

    private async Task<CursorPage<PackingQueueOrder>> QueueAsync(Guid packer, string query = "") =>
        await ReadAsync<CursorPage<PackingQueueOrder>>(await SendAsync("GET", query, packer));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    private Task<HttpResponseMessage> SendAsync(string method, string path, Guid? subject, object? body = null) =>
        SendToAsync(method, $"/orders{path}", subject, body: body);

    private async Task<HttpResponseMessage> SendToAsync(
        string method,
        string path,
        Guid? subject,
        string permissions = OrderingPermissions.Fulfil,
        object? body = null)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = new(new HttpMethod(method), $"/v1/packing{path}");
        if (subject is { } id)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, id.ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        if (body is not null)
            request.Content = JsonContent.Create(body);

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
