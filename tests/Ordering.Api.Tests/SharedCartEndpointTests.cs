using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Api.Endpoints;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.Sharing;
using Ordering.Application.Carts.Sharing.GetReturnedCarts;
using Ordering.Application.Carts.Sharing.GetSharedCart;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Infrastructure.Carts;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>A cart shared, copied, returned and settled over HTTP and a real database (ADR-355).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SharedCartEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Sender = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly Guid Recipient = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_cart_goes_out_by_a_link_and_comes_back_as_differences_its_sender_settles()
    {
        Guid lamp = await SeedPriceAsync(30m, "Moon lamp");
        Guid chair = await SeedPriceAsync(50m);
        Guid shelf = await SeedPriceAsync(70m);
        using HttpClient sender = Authenticated(Sender);
        using HttpClient recipient = Authenticated(Recipient);
        await SetAsync(sender, lamp, 1m);
        await SetAsync(sender, chair, 1m);

        SharedCartLink link = await ShareAsync(sender);
        recipient.DefaultRequestHeaders.Add(SharedCartEndpoints.HeaderName, link.Token);
        CartView copy = await AdoptAsync(recipient);
        copy.IsCopy.ShouldBeTrue();
        copy.Quote.ShouldNotBeNull().Total.ShouldBe(80m);

        await SetAsync(recipient, lamp, 3m);
        await SetAsync(recipient, shelf, 2m);
        await recipient.DeleteAsync($"/v1/cart/lines/{chair}", Ct);
        (await ReturnAsync(recipient)).Differences.ShouldBe(3);
        (await ReturnedAsync(recipient)).ShouldBeEmpty("it was returned to somebody else");

        // Changed since it was shared, which the sender is shown beside what came back.
        await SetAsync(sender, chair, 4m);
        ReturnedCartView returned = (await ReturnedAsync(sender)).ShouldHaveSingleItem();
        returned.Differences.ShouldBe(
            [
                new ReturnedDifferenceView(lamp, "Moon lamp", UnitsOfMeasure.Piece, 1m, 3m, 1m),
                new ReturnedDifferenceView(chair, null, UnitsOfMeasure.Piece, 1m, null, 4m),
                new ReturnedDifferenceView(shelf, null, UnitsOfMeasure.Piece, null, 2m, null)
            ]);

        CartView cart = await SettleAsync(sender, returned.Id, lamp, apply: true);
        cart.Lines.Select(l => (l.ProductId, l.Quantity)).ShouldBe([(lamp, 3m), (chair, 4m)]);
        cart.IsCopy.ShouldBeFalse();
        await SettleAsync(sender, returned.Id, chair, apply: false);
        (await ReturnedAsync(sender)).ShouldHaveSingleItem().Differences.ShouldHaveSingleItem().ProductId
            .ShouldBe(shelf);
        cart = await SettleAsync(sender, returned.Id, shelf, apply: true);

        cart.Lines.Select(l => (l.ProductId, l.Quantity)).ShouldBe([(lamp, 3m), (chair, 4m), (shelf, 2m)]);
        (await ReturnedAsync(sender)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Anybody_with_the_link_reads_what_was_shared_and_nothing_of_who_shared_it()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient sender = Authenticated(Sender);
        using HttpClient visitor = fixture.Factory.CreateClient();
        await SetAsync(sender, lamp, 2m);
        SharedCartLink link = await ShareAsync(sender);
        await SetAsync(sender, lamp, 9m);

        HttpResponseMessage read = await ReadAsync(visitor, link.Token);

        read.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        (await read.Content.ReadAsStringAsync(Ct)).ShouldNotContain(Sender.ToString());
        SharedCartView view = (await read.Content.ReadFromJsonAsync<SharedCartView>(Ct)).ShouldNotBeNull();
        view.Own.ShouldBeFalse();
        view.ExpiresAt.ShouldBe(link.ExpiresAt);
        view.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(2m);
        view.Quote.ShouldNotBeNull().Total.ShouldBe(60m);

        await fixture.ExecuteAsync("UPDATE ordering.ProductPrices SET Amount = 40");
        (await ViewAsync(visitor, link.Token)).Quote.ShouldNotBeNull().Total.ShouldBe(80m, "priced as it is read");
        (await ViewAsync(sender, link.Token)).Own.ShouldBeTrue();
    }

    [Fact]
    public async Task A_link_says_whether_it_is_unknown_or_has_expired_until_its_row_goes()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient sender = Authenticated(Sender);
        using HttpClient visitor = fixture.Factory.CreateClient();
        await SetAsync(sender, lamp, 1m);
        SharedCartLink link = await ShareAsync(sender);
        TimeSpan window = fixture.Factory.Services.GetRequiredService<SharedCartOptions>().Window;

        await AssertRefusedAsync(await visitor.GetAsync("/v1/shared-cart", Ct), "shared_cart.not_found");
        await AssertRefusedAsync(
            await ReadAsync(visitor, SharedCartToken.Mint().Token),
            "shared_cart.not_found");

        await ExpireAsync(TimeSpan.FromMinutes(1));
        (await SweepAsync()).ShouldBe(0);
        await AssertRefusedAsync(await ReadAsync(visitor, link.Token), "shared_cart.expired");

        await ExpireAsync(window + TimeSpan.FromMinutes(1));
        (await SweepAsync()).ShouldBe(1);
        await AssertRefusedAsync(await ReadAsync(visitor, link.Token), "shared_cart.not_found");

        Task ExpireAsync(TimeSpan ago) =>
            fixture.ExecuteAsync("UPDATE ordering.SharedCarts SET ExpiresAt = {0}", DateTimeOffset.UtcNow - ago);
    }

    [Fact]
    public async Task A_returned_copy_nobody_settles_is_deleted_after_the_window()
    {
        using HttpClient sender = Authenticated(Sender);
        await ExchangeAsync(sender);
        TimeSpan window = fixture.Factory.Services.GetRequiredService<SharedCartOptions>().Window;
        (await SweepAsync()).ShouldBe(0);

        await fixture.ExecuteAsync(
            "UPDATE ordering.ReturnedCarts SET ReturnedAt = {0}",
            DateTimeOffset.UtcNow - window - TimeSpan.FromMinutes(1));

        (await SweepAsync()).ShouldBe(1);
        (await ReturnedAsync(sender)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_placed_from_a_copy_leaves_nothing_to_return()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient sender = Authenticated(Sender);
        using HttpClient recipient = Authenticated(Recipient);
        await SetAsync(sender, lamp, 1m);
        recipient.DefaultRequestHeaders.Add(SharedCartEndpoints.HeaderName, (await ShareAsync(sender)).Token);
        CartView copy = await AdoptAsync(recipient);

        (await recipient.PostAsJsonAsync(
            "/v1/orders",
            new PlaceOrderCommand(
                Guid.CreateVersion7(),
                [new PlaceOrderItem(lamp, 1m)],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EUR",
                CartVersion: copy.Version),
            Ct)).IsSuccessStatusCode.ShouldBeTrue();

        HttpResponseMessage refused = await recipient.PostAsync("/v1/cart/copy/return", null, Ct);
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("cart.not_a_copy");
    }

    [Fact]
    public async Task A_return_that_names_another_link_than_the_copys_is_refused()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient sender = Authenticated(Sender);
        using HttpClient recipient = Authenticated(Recipient);
        await SetAsync(sender, lamp, 1m);
        string first = (await ShareAsync(sender)).Token;
        await SetAsync(sender, lamp, 2m);
        recipient.DefaultRequestHeaders.Add(SharedCartEndpoints.HeaderName, (await ShareAsync(sender)).Token);
        await AdoptAsync(recipient);

        using HttpRequestMessage request = new(HttpMethod.Post, "/v1/cart/copy/return");
        request.Headers.Add(SharedCartEndpoints.HeaderName, first);
        using HttpClient elsewhere = Authenticated(Recipient);
        HttpResponseMessage refused = await elsewhere.SendAsync(request, Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("cart.other_copy");
        (await ReturnedAsync(sender)).ShouldBeEmpty();

        // A return that names no link sends back whatever copy the cart is.
        await ReturnAsync(elsewhere);
    }

    [Fact]
    public async Task Two_recipients_of_one_link_return_a_copy_each()
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient sender = Authenticated(Sender);
        await SetAsync(sender, lamp, 1m);
        string token = (await ShareAsync(sender)).Token;

        foreach ((Guid customer, decimal quantity) in new[] { (Recipient, 2m), (Guid.CreateVersion7(), 3m) })
        {
            using HttpClient recipient = Authenticated(customer);
            recipient.DefaultRequestHeaders.Add(SharedCartEndpoints.HeaderName, token);
            await AdoptAsync(recipient);
            await SetAsync(recipient, lamp, quantity);
            await ReturnAsync(recipient);
            await ReturnAsync(recipient);
        }

        (await ReturnedAsync(sender)).SelectMany(r => r.Differences).Select(d => d.Returned)
            .ShouldBe([3m, 2m], "the latest first, and a repeat adds none");
    }

    [Fact]
    public async Task A_settlement_that_does_not_say_which_is_refused()
    {
        using HttpClient sender = Authenticated(Sender);
        (Guid returned, Guid product) = await ExchangeAsync(sender);

        HttpResponseMessage refused = await sender.PutAsJsonAsync(
            $"/v1/cart/returned/{returned}/differences/{product}",
            new SettleDifferenceRequest(null),
            Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReturnedAsync(sender)).ShouldHaveSingleItem();
    }

    /// <summary>One edited copy on its way back to <paramref name="sender"/>, with one difference.</summary>
    private async Task<(Guid Returned, Guid Product)> ExchangeAsync(HttpClient sender)
    {
        Guid lamp = await SeedPriceAsync(30m);
        using HttpClient recipient = Authenticated(Recipient);
        await SetAsync(sender, lamp, 1m);
        recipient.DefaultRequestHeaders.Add(SharedCartEndpoints.HeaderName, (await ShareAsync(sender)).Token);
        await AdoptAsync(recipient);
        await SetAsync(recipient, lamp, 2m);
        await ReturnAsync(recipient);

        return ((await ReturnedAsync(sender)).ShouldHaveSingleItem().Id, lamp);
    }

    private static async Task<SharedCartLink> ShareAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsync("/v1/cart/share", null, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        CacheControlHeaderValue caching = response.Headers.CacheControl.ShouldNotBeNull();
        (caching.NoStore, caching.NoTransform).ShouldBe((true, true), "this body holds the token (ADR-020)");

        return (await response.Content.ReadFromJsonAsync<SharedCartLink>(Ct)).ShouldNotBeNull();
    }

    private static async Task<HttpResponseMessage> ReadAsync(HttpClient client, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/shared-cart");
        request.Headers.Add(SharedCartEndpoints.HeaderName, token);

        return await client.SendAsync(request, Ct);
    }

    private static async Task<SharedCartView> ViewAsync(HttpClient client, string token) =>
        (await (await ReadAsync(client, token)).Content.ReadFromJsonAsync<SharedCartView>(Ct)).ShouldNotBeNull();

    private static async Task<CartView> AdoptAsync(HttpClient client) =>
        await ViewOf(await client.PostAsJsonAsync("/v1/cart/copy", new AdoptSharedCartRequest(), Ct));

    private static async Task<ReturnedCopy> ReturnAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsync("/v1/cart/copy/return", null, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<ReturnedCopy>(Ct)).ShouldNotBeNull();
    }

    private static async Task<IReadOnlyList<ReturnedCartView>> ReturnedAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ReturnedCartView[]>("/v1/cart/returned", Ct)).ShouldNotBeNull();

    private static async Task<CartView> SettleAsync(HttpClient client, Guid returned, Guid product, bool apply) =>
        await ViewOf(
            await client.PutAsJsonAsync(
                $"/v1/cart/returned/{returned}/differences/{product}",
                new SettleDifferenceRequest(apply),
                Ct));

    private static async Task<CartView> SetAsync(HttpClient client, Guid product, decimal quantity) =>
        await ViewOf(
            await client.PutAsJsonAsync($"/v1/cart/lines/{product}", new SetCartLineRequest(quantity, "EUR"), Ct));

    private static async Task<CartView> ViewOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<CartView>(Ct)).ShouldNotBeNull();
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string code)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain(code);
    }

    private Task<int> SweepAsync() =>
        fixture.Factory.Services.GetRequiredService<AbandonedCartService>().DeleteAsync(Ct);

    private HttpClient Authenticated(Guid caller)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, caller.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        return client;
    }

    private async Task<Guid> SeedPriceAsync(decimal amount, string? name = null)
    {
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, 'EUR', {1}, 1, SYSDATETIMEOFFSET());
            """,
            product,
            amount);
        if (name is not null)
        {
            await fixture.ExecuteAsync(
                "INSERT INTO ordering.Products (ProductId, Name, NamedAt) VALUES ({0}, {1}, SYSDATETIMEOFFSET())",
                product,
                name);
        }

        return product;
    }
}
