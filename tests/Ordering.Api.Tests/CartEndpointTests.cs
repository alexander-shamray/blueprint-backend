using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ordering.Api.Endpoints;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.SetCartTerms;
using Ordering.Application.Carts.Visitors;
using Ordering.Application.Carts.Visitors.OpenVisitorCart;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Domain.Carts;
using Ordering.Infrastructure.Carts;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The cart over HTTP and a real database: its row, its owner, its order and its end (ADR-349).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class CartEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Caller = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly Guid Stranger = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly AddressDto Home = new("1 Test Street", null, "Almaty", "050000", "KZ");

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Every_change_is_stored_and_answers_with_the_whole_cart()
    {
        Guid lamp = await SeedPriceAsync(30m);
        Guid chair = await SeedPriceAsync(50m);
        using HttpClient client = Authenticated(Caller);

        (await SetAsync(client, lamp, 2m)).Version.ShouldBe(1);
        CartView view = await SetAsync(client, chair, 1m);
        view.Version.ShouldBe(2);
        view.Quote.ShouldNotBeNull().Total.ShouldBe(110m);

        view = await ViewOf(
            await client.PutAsJsonAsync(
                "/v1/cart/terms",
                new SetCartTermsCommand("EUR", ["SPRING"], new CartDestination("050000", "Almaty", "KZ")),
                Ct));
        view.Problem.ShouldNotBeNull().Code.ShouldBe("order.code_unknown");
        view.Problem.RefusedCode.ShouldBe("SPRING");
        view.Destination.ShouldBe(new CartDestination("050000", "Almaty", "KZ"));

        // Replaced and then taken away, which the one row has to follow each time.
        view = await ViewOf(
            await client.PutAsJsonAsync(
                "/v1/cart/terms",
                new SetCartTermsCommand("EUR", null, new CartDestination("010000", "Astana", "KZ")),
                Ct));
        view.Destination.ShouldBe(new CartDestination("010000", "Astana", "KZ"));
        view = await ViewOf(await client.PutAsJsonAsync("/v1/cart/terms", new SetCartTermsCommand("EUR"), Ct));
        view.Destination.ShouldBeNull();

        view = await ViewOf(await client.DeleteAsync($"/v1/cart/lines/{lamp}", Ct));
        view.Version.ShouldBe(6);
        view.Lines.ShouldHaveSingleItem().ProductId.ShouldBe(chair);
        (await ViewOf(await client.GetAsync("/v1/cart", Ct))).Lines.ShouldBe(view.Lines);

        view = await ViewOf(await client.DeleteAsync("/v1/cart", Ct));
        view.Version.ShouldBe(7);
        view.Lines.ShouldBeEmpty();
        view.Quote.ShouldBeNull();
        (await CartsAsync()).ShouldBe(1, "an emptied cart keeps its row and the version on it");
    }

    [Fact]
    public async Task A_cart_is_its_own_customers_and_nobody_elses()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient client = Authenticated(Caller);
        using HttpClient stranger = Authenticated(Stranger);
        await SetAsync(client, lamp, 2m);

        (await ViewOf(await stranger.GetAsync("/v1/cart", Ct))).Version.ShouldBe(0);
        await stranger.DeleteAsync("/v1/cart", Ct);
        (await SetAsync(stranger, lamp, 1m)).Version.ShouldBe(1);

        (await ViewOf(await client.GetAsync("/v1/cart", Ct))).Lines.ShouldHaveSingleItem().Quantity.ShouldBe(2m);
    }

    [Fact]
    public async Task An_order_empties_the_cart_it_names_and_a_stale_one_is_told_what_changed()
    {
        Guid lamp = await SeedPriceAsync(30m);
        Guid chair = await SeedPriceAsync(50m);
        using HttpClient client = Authenticated(Caller);
        CartView shown = await SetAsync(client, lamp, 2m);
        await SetAsync(client, chair, 1m);
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [new PlaceOrderItem(lamp, 2m)],
            Home,
            "EUR",
            CartVersion: shown.Version);

        HttpResponseMessage refused = await client.PostAsJsonAsync("/v1/orders", command, Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string problem = await refused.Content.ReadAsStringAsync(Ct);
        problem.ShouldContain("order.cart_changed");
        problem.ShouldContain($"version 2: {chair} was added at 1");
        (await OrdersAsync()).ShouldBe(0);

        HttpResponseMessage placed = await client.PostAsJsonAsync(
            "/v1/orders",
            command with { Items = [new PlaceOrderItem(chair, 1m), new PlaceOrderItem(lamp, 2m)], CartVersion = 2 },
            Ct);

        placed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await OrdersAsync()).ShouldBe(1);
        CartView after = await ViewOf(await client.GetAsync("/v1/cart", Ct));
        after.Lines.ShouldBeEmpty();
        after.Version.ShouldBe(3);
    }

    [Fact]
    public async Task Two_orders_sent_at_once_from_one_cart_place_one()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient client = Authenticated(Caller);
        CartView shown = await SetAsync(client, lamp, 1m);

        HttpResponseMessage[] answers = await Task.WhenAll(
            Enumerable.Range(0, 2).Select(_ => client.PostAsJsonAsync(
                "/v1/orders",
                new PlaceOrderCommand(
                    Guid.CreateVersion7(),
                    [new PlaceOrderItem(lamp, 1m)],
                    Home,
                    "EUR",
                    CartVersion: shown.Version),
                Ct)));

        answers.Select(a => a.StatusCode).Order().ShouldBe([HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity]);
        (await OrdersAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_cart_nobody_changed_for_its_window_is_deleted_and_a_younger_one_is_kept()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient client = Authenticated(Caller);
        using HttpClient stranger = Authenticated(Stranger);
        await SetAsync(client, lamp, 1m);
        await SetAsync(stranger, lamp, 1m);
        TimeSpan window = fixture.Factory.Services.GetRequiredService<IOptions<CartOptions>>().Value.AbandonedAfter;
        const string Age = "UPDATE ordering.Carts SET ChangedAt = {0} WHERE CustomerId = {1}";
        await fixture.ExecuteAsync(Age, DateTimeOffset.UtcNow - window - TimeSpan.FromMinutes(1), Caller);
        await fixture.ExecuteAsync(Age, DateTimeOffset.UtcNow - window + TimeSpan.FromMinutes(10), Stranger);

        int deleted = await fixture.Factory.Services.GetRequiredService<AbandonedCartService>().DeleteAsync(Ct);

        deleted.ShouldBe(1);
        (await ViewOf(await client.GetAsync("/v1/cart", Ct))).Version.ShouldBe(0);
        (await ViewOf(await stranger.GetAsync("/v1/cart", Ct))).Version.ShouldBe(1);
    }

    [Fact]
    public async Task A_visitors_cart_is_kept_under_the_hash_of_the_token_it_was_opened_with()
    {
        Guid lamp = await SeedPriceAsync(30m);
        Guid chair = await SeedPriceAsync(50m);
        using HttpClient visitor = fixture.Factory.CreateClient();

        OpenedVisitorCart opened = await OpenAsync(visitor, lamp, 2m);

        opened.Cart.Version.ShouldBe(1);
        opened.Cart.Quote.ShouldNotBeNull().Total.ShouldBe(60m);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = CONVERT(varchar(64), TokenHash, 2) FROM ordering.VisitorCarts"))
            .ShouldBe(VisitorToken.KeyOf(opened.Token).Hash);

        CartView view = await ViewOf(
            await visitor.PutAsJsonAsync(
                $"/v1/visitor-cart/lines/{chair}",
                new SetCartLineRequest(1m, "EUR"),
                Ct));
        view.Quote.ShouldNotBeNull().Total.ShouldBe(110m);
        view = await ViewOf(
            await visitor.PutAsJsonAsync(
                "/v1/visitor-cart/terms",
                new SetVisitorCartTermsRequest("EUR", null, new CartDestination("050000", "Almaty", "KZ")),
                Ct));
        view.Destination.ShouldBe(new CartDestination("050000", "Almaty", "KZ"));
        view = await ViewOf(await visitor.DeleteAsync($"/v1/visitor-cart/lines/{lamp}", Ct));
        view.Lines.ShouldHaveSingleItem().ProductId.ShouldBe(chair);

        HttpResponseMessage read = await visitor.GetAsync("/v1/visitor-cart", Ct);
        read.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue("one address answers every visitor");
        (await ViewOf(read)).Version.ShouldBe(4);

        (await ViewOf(await visitor.DeleteAsync("/v1/visitor-cart", Ct))).Lines.ShouldBeEmpty();
        (await VisitorCartsAsync()).ShouldBe(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no-such-token")]
    public async Task A_token_that_names_no_cart_is_shown_an_empty_one_and_can_change_none(string? token)
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient visitor = fixture.Factory.CreateClient();
        if (token is not null)
            visitor.DefaultRequestHeaders.Add(VisitorCartEndpoints.HeaderName, token);

        (await ViewOf(await visitor.GetAsync("/v1/visitor-cart", Ct))).Version.ShouldBe(0);
        HttpResponseMessage refused = await visitor.PutAsJsonAsync(
            $"/v1/visitor-cart/lines/{lamp}",
            new SetCartLineRequest(1m, "EUR"),
            Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("cart.not_found");
        (await VisitorCartsAsync()).ShouldBe(0, "a row is made by the one route the edge counts (ADR-350)");
    }

    [Fact]
    public async Task A_merge_moves_the_visitors_cart_into_the_customers_and_its_token_then_names_nothing()
    {
        Guid lamp = await SeedPriceAsync(30m);
        Guid chair = await SeedPriceAsync(50m);
        using HttpClient visitor = fixture.Factory.CreateClient();
        OpenedVisitorCart opened = await OpenAsync(visitor, lamp, 1m);
        await visitor.PutAsJsonAsync($"/v1/visitor-cart/lines/{chair}", new SetCartLineRequest(1m, "EUR"), Ct);
        await visitor.PutAsJsonAsync(
            "/v1/visitor-cart/terms",
            new SetVisitorCartTermsRequest("EUR", null, new CartDestination("050000", "Almaty", "KZ")),
            Ct);
        using HttpClient client = Authenticated(Caller);
        await SetAsync(client, lamp, 2m);
        client.DefaultRequestHeaders.Add(VisitorCartEndpoints.HeaderName, opened.Token);

        MergedCart merged = await MergeAsync(client);

        merged.Cart.Lines.Select(l => (l.ProductId, l.Quantity)).ShouldBe([(lamp, 2m), (chair, 1m)]);
        merged.Cart.Destination.ShouldBe(new CartDestination("050000", "Almaty", "KZ"));
        merged.ProductsLeftOut.ShouldBeEmpty();
        (await VisitorCartsAsync()).ShouldBe(0);
        (await ViewOf(await visitor.GetAsync("/v1/visitor-cart", Ct))).Version.ShouldBe(0);

        (await MergeAsync(client)).Cart.Version.ShouldBe(merged.Cart.Version);
    }

    [Fact]
    public async Task Changes_of_one_visitors_cart_sent_at_once_are_all_made()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient visitor = fixture.Factory.CreateClient();
        await OpenAsync(visitor, lamp, 1m);

        HttpResponseMessage[] answers = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => visitor.PutAsJsonAsync(
                $"/v1/visitor-cart/lines/{Guid.CreateVersion7()}",
                new SetCartLineRequest(1m, "EUR"),
                Ct)));

        answers.ShouldAllBe(a => a.StatusCode == HttpStatusCode.OK);
        (await ViewOf(await visitor.GetAsync("/v1/visitor-cart", Ct))).Lines.Count.ShouldBe(9);
    }

    [Fact]
    public async Task One_visitors_cart_merged_twice_at_once_goes_to_one_customer()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient visitor = fixture.Factory.CreateClient();
        OpenedVisitorCart opened = await OpenAsync(visitor, lamp, 1m);
        using HttpClient client = Authenticated(Caller);
        using HttpClient stranger = Authenticated(Stranger);
        client.DefaultRequestHeaders.Add(VisitorCartEndpoints.HeaderName, opened.Token);
        stranger.DefaultRequestHeaders.Add(VisitorCartEndpoints.HeaderName, opened.Token);

        MergedCart[] merged = await Task.WhenAll(MergeAsync(client), MergeAsync(stranger));

        merged.Sum(m => m.Cart.Lines.Count).ShouldBe(1);
        (await CartsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_visitors_cart_has_a_shorter_window_than_a_customers()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient visitor = fixture.Factory.CreateClient();
        using HttpClient client = Authenticated(Caller);
        await OpenAsync(visitor, lamp, 1m);
        await SetAsync(client, lamp, 1m);
        CartOptions windows = fixture.Factory.Services.GetRequiredService<IOptions<CartOptions>>().Value;
        DateTimeOffset left = DateTimeOffset.UtcNow - windows.VisitorAbandonedAfter - TimeSpan.FromMinutes(1);
        await fixture.ExecuteAsync("UPDATE ordering.VisitorCarts SET ChangedAt = {0}", left);
        await fixture.ExecuteAsync("UPDATE ordering.Carts SET ChangedAt = {0}", left);

        int deleted = await fixture.Factory.Services.GetRequiredService<AbandonedCartService>().DeleteAsync(Ct);

        deleted.ShouldBe(1);
        (await VisitorCartsAsync()).ShouldBe(0);
        (await CartsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task The_cart_takes_the_permission_placing_an_order_takes()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        (await client.GetAsync("/v1/cart", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Caller.ToString());
        (await client.GetAsync("/v1/cart", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PostAsync("/v1/cart/merge", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    /// <summary>Opens a cart and leaves its token on the client, as a browser that kept it would.</summary>
    private static async Task<OpenedVisitorCart> OpenAsync(HttpClient visitor, Guid product, decimal quantity)
    {
        HttpResponseMessage response = await visitor.PostAsJsonAsync(
            "/v1/visitor-cart",
            new OpenVisitorCartCommand(product, quantity, "EUR"),
            Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        CacheControlHeaderValue caching = response.Headers.CacheControl.ShouldNotBeNull();
        (caching.NoStore, caching.NoTransform).ShouldBe((true, true), "this body holds the token (ADR-020)");
        OpenedVisitorCart opened =
            (await response.Content.ReadFromJsonAsync<OpenedVisitorCart>(Ct)).ShouldNotBeNull();
        visitor.DefaultRequestHeaders.Add(VisitorCartEndpoints.HeaderName, opened.Token);

        return opened;
    }

    private static async Task<MergedCart> MergeAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsync("/v1/cart/merge", null, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<MergedCart>(Ct)).ShouldNotBeNull();
    }

    private HttpClient Authenticated(Guid caller)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, caller.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        return client;
    }

    private static async Task<CartView> SetAsync(HttpClient client, Guid product, decimal quantity) =>
        await ViewOf(
            await client.PutAsJsonAsync(
                $"/v1/cart/lines/{product}",
                new SetCartLineRequest(quantity, "EUR"),
                Ct));

    private static async Task<CartView> ViewOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<CartView>(Ct)).ShouldNotBeNull();
    }

    private Task<int> OrdersAsync() => fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders");

    private Task<int> CartsAsync() => fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Carts");

    private Task<int> VisitorCartsAsync() =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.VisitorCarts");

    private async Task<Guid> SeedPriceAsync(decimal amount)
    {
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, 'EUR', {1}, 1, SYSDATETIMEOFFSET());
            """,
            product,
            amount);

        return product;
    }
}
