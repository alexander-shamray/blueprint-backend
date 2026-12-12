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
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Application.Orders.Packing.GetPackingQueue;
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
    [InlineData("GET", "")]
    [InlineData("GET", "/{id}")]
    [InlineData("POST", "/{id}/claim")]
    [InlineData("DELETE", "/{id}/claim")]
    [InlineData("POST", "/{id}/amendments")]
    [InlineData("POST", "/{id}/packed")]
    public async Task Every_route_refuses_a_caller_without_the_permission_and_one_who_is_nobody(
        string method,
        string route)
    {
        Order order = await SeedAsync();
        string path = route.Replace("{id}", order.Id.Value.ToString(), StringComparison.Ordinal);

        HttpResponseMessage another = await SendAsync(
            method,
            path,
            Alice,
            "orders:write orders:cancel orders:admin orders:list orders:saga-read orders:personal-data");
        HttpResponseMessage nobody = await SendAsync(method, path, subject: null);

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
        shown.Lines.Single(l => l.Unit != "KGM").QuantityStep.ShouldBeNull("nothing was published for it here");

        (await PackAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PackAsync(order, Alice)).StatusCode.ShouldBe(HttpStatusCode.NoContent, "a retry finds it packed");

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Packed);
        (await QueueAsync(Alice)).Items.ShouldBeEmpty();
        (await SendAsync("GET", $"/{order.Id.Value}", Alice)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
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
    public async Task The_bound_and_the_body_are_judged_by_the_server()
    {
        Order order = await SeedAsync();
        await ClaimAsync(order, Alice);

        HttpResponseMessage over = await AmendAsync(order, Alice, 2.3m);
        over.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement problem = await over.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe("order.amendment_refused");
        problem.GetProperty("detail").GetString()!.ShouldContain("upper bound");

        (await AmendAsync(order, Alice, 1.9m, Guid.Empty)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (object body in new object[]
        {
            new { amendmentId = Guid.NewGuid() },
            new { amendmentId = Guid.NewGuid(), lines = new object?[] { null } }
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

    // Apples by the kilogram at 4.00 with a tenth's tolerance, and three loaves at 2.50, for a buyer whose address
    // every read here must keep to itself.
    private async Task<Order> SeedAsync(
        DateTimeOffset? placedAt = null,
        bool confirmed = true,
        Action<Order>? change = null)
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
                (apples, "KGM", 2m, Money.Of(4m, "EUR"), 0.1m),
                (ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)
            ],
            "EUR",
            [],
            at);
        if (confirmed)
        {
            order.ConfirmStock(at);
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

        return order;
    }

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

    private async Task<PackingOrder> ShowAsync(Order order, Guid packer) =>
        await ReadAsync<PackingOrder>(await SendAsync("GET", $"/{order.Id.Value}", packer));

    private async Task<CursorPage<PackingQueueOrder>> QueueAsync(Guid packer, string query = "") =>
        await ReadAsync<CursorPage<PackingQueueOrder>>(await SendAsync("GET", query, packer));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    private async Task<HttpResponseMessage> SendAsync(
        string method,
        string path,
        Guid? subject,
        string permissions = OrderingPermissions.Fulfil,
        object? body = null)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = new(new HttpMethod(method), $"/v1/packing/orders{path}");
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
