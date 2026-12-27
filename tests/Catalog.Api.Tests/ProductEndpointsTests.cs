using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Catalog.Application.Products.GetProducts;
using Catalog.Application.Products.SetSuspension;
using Catalog.Infrastructure.Search;
using Catalog.TestSupport;
using Common.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>§12.4's third level: status codes, serialisation and authorization, over HTTP.</summary>
/// <remarks>Every write states its principal explicitly, as §12.4 requires of a fixture.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class ProductEndpointsTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>The seller <see cref="PublishAsync"/> publishes as, and the caller a write defaults to.</summary>
    private readonly Guid _seller = Guid.CreateVersion7();

    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _client = fixture.Factory.CreateClient();
        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed record PageDto(List<ItemDto> Items, string? NextCursor);

    private sealed record ItemDto(
        Guid ProductId,
        string Name,
        string? ThumbnailUrl,
        decimal Amount,
        string Currency,
        DateTimeOffset PublishedAt,
        int? QuantityAvailable);

    /// <summary>A fresh <c>CommandId</c> per call (§8.5), as this test's seller.</summary>
    private Task<HttpResponseMessage> PublishAsync(string name, decimal amount = 10m) =>
        PostAsAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = name,
                ImageKey = (string?)null,
                Amount = amount,
                Currency = "EUR"
            },
            _seller);

    /// <summary>A publish as a caller holding <paramref name="permissions"/>, or as no principal when null.</summary>
    private Task<HttpResponseMessage> PostAsync(object body, string? permissions)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/v1/catalog/products")
        {
            Content = JsonContent.Create(body)
        };

        if (permissions is not null)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_same_command_id_from_the_same_caller_replays_instead_of_publishing_twice()
    {
        // §8.5 end to end, from HTTP through the registered pipeline and a real Redis to SQL. The caller is pinned
        // because the key is subject:operation:commandId, and PostAsync mints a fresh caller per call.
        var caller = Guid.CreateVersion7();
        var commandId = Guid.CreateVersion7();
        object body = new
        {
            CommandId = commandId,
            Name = "Walnut desk",
            ImageKey = (string?)null,
            Amount = 10m,
            Currency = "EUR"
        };

        HttpResponseMessage first = await PostAsAsync(body, caller);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage second = await PostAsAsync(body, caller);

        // The status alone proves little (§10.5), so the id below separates a replay from a second run.
        second.StatusCode.ShouldBe(
            HttpStatusCode.OK,
            "a replay returns the first attempt's outcome, not a fresh decision");

        Guid firstId = await first.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        Guid secondId = await second.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        secondId.ShouldBe(
            firstId,
            "the replayed payload is the first attempt's ProductId — a second id would mean the " +
            "command ran again and the response merely looked the same");

        // The half no status code carries: two runs would leave two rows.
        int rows = await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products");
        rows.ShouldBe(1, "the claim is what stops the second attempt reaching the handler (§8.5)");
    }

    /// <summary><see cref="PostAsync"/> with the caller pinned, for a test about the key or the seller.</summary>
    private Task<HttpResponseMessage> PostAsAsync(object body, Guid caller)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/v1/catalog/products")
        {
            Content = JsonContent.Create(body)
        };

        request.Headers.Add(TestAuthHandler.UserHeader, caller.ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, CatalogPermissions.Write);

        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Publishing_with_the_sellers_own_upload_stores_a_url_built_from_the_destination_key()
    {
        fixture.Factory.ImageStore.Reset();
        string upload = ProductImageKeys.UploadKey(_seller, Guid.CreateVersion7(), "jpg");
        fixture.Factory.ImageStore.Upload(upload);

        HttpResponseMessage response = await PostAsAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Walnut desk",
                ImageKey = upload,
                Amount = 10m,
                Currency = "EUR"
            },
            _seller);

        response.IsSuccessStatusCode.ShouldBeTrue();
        Guid id = await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        // The key names the object the seller uploaded; the URL a reader gets is the platform's own (§10.8).
        string stored = await fixture.ScalarAsync<string>(
            "SELECT Value = ThumbnailUrl FROM catalog.Products WHERE Id = {0}",
            id);
        stored.ShouldStartWith($"{FakeProductImageStore.PublicBase}/products/{_seller}/");
        stored.ShouldEndWith(".jpg");
    }

    [Theory]
    [InlineData("https://evil.example/desk.jpg")]
    [InlineData("javascript:alert(1)")]
    public async Task A_url_in_the_keys_place_is_a_422_and_publishes_nothing(string url)
    {
        HttpResponseMessage response = await PostAsAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Walnut desk",
                ImageKey = url,
                Amount = 10m,
                Currency = "EUR"
            },
            _seller);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("\"code\":\"product.image_key_invalid\"");

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products")).ShouldBe(0);
    }

    [Fact]
    public async Task Another_sellers_upload_cannot_be_attached()
    {
        fixture.Factory.ImageStore.Reset();
        string theirs = ProductImageKeys.UploadKey(Guid.CreateVersion7(), Guid.CreateVersion7(), "png");
        fixture.Factory.ImageStore.Upload(theirs);

        HttpResponseMessage response = await PostAsAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Walnut desk",
                ImageKey = theirs,
                Amount = 10m,
                Currency = "EUR"
            },
            _seller);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        fixture.Factory.ImageStore.Copies.ShouldBeEmpty();
    }

    [Fact]
    public async Task Publishing_without_a_token_is_a_401()
    {
        // No X-Test-User header, so the challenge stands. This catches the policy being dropped from the endpoint,
        // not UseAuthentication being dropped, since WebApplication adds that middleware itself (§4.2).
        HttpResponseMessage response = await PostAsync(
            new { Name = "Walnut desk", ImageKey = (string?)null, Amount = 10m, Currency = "EUR" },
            permissions: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // In the platform's one error shape (§10.5), which a bodiless challenge gets from UseStatusCodePages.
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");

        int rows = await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products");
        rows.ShouldBe(0, "a refused request must not reach the handler");
    }

    [Fact]
    public async Task Publishing_with_the_wrong_permission_is_a_403()
    {
        // A real caller with the wrong grant, the case a fixture that grants everything hides.
        HttpResponseMessage response = await PostAsync(
            new { Name = "Walnut desk", ImageKey = (string?)null, Amount = 10m, Currency = "EUR" },
            permissions: "catalog:read");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");

        int rows = await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products");
        rows.ShouldBe(0, "a refused request must not reach the handler");

        // Which scheme forbids, which a bare 403 cannot show: DefaultForbidScheme is unset and falls back to the
        // challenge scheme, so the test scheme answers.
        IAuthenticationSchemeProvider schemes =
            fixture.Factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        AuthenticationScheme? forbid = await schemes.GetDefaultForbidSchemeAsync();

        forbid.ShouldNotBeNull().Name.ShouldBe(TestAuthHandler.SchemeName);
    }

    [Fact]
    public async Task The_listing_is_reachable_without_a_token()
    {
        // §10.2's catalog-public route names `anonymous`, and only a request without a token shows the group's
        // policy does not reach this endpoint.
        HttpResponseMessage response = await _client.GetAsync(
            "/v1/catalog/products",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Publishing_a_product_returns_200_with_the_new_id()
    {
        // 200 with a Guid body is also the overload pin §10.5 warns about: a
        // Result<T> that resolved to the void ToHttpResult would 204 the id
        // away, and only this boundary can see that.
        HttpResponseMessage response = await PublishAsync("Walnut desk");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Publishing_without_an_amount_is_a_400_not_a_free_product()
    {
        // An omitted amount is the validator's 400 rather than a free product; authorised, so the 400 is not a 401.
        HttpResponseMessage response = await PostAsync(
            new { Name = "Walnut desk", Currency = "EUR" },
            CatalogPermissions.Write);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("Amount");

        int rows = await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products");
        rows.ShouldBe(0);
    }

    [Fact]
    public async Task Publishing_an_invalid_product_returns_400_with_field_keyed_errors()
    {
        // The ValidationBehavior path over the wire (§6.3 → §10.5): thrown
        // ValidationException, translated to problem+json with an errors
        // dictionary keyed by field — no handler ran, no row exists.
        HttpResponseMessage response = await PublishAsync("", amount: -1m);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("Name");
        body.ShouldContain("Amount");
    }

    [Fact]
    public async Task The_published_product_comes_back_through_the_listing()
    {
        // The whole slice, wire to wire: POST persists through the real
        // pipeline and transaction behaviour, GET reads it back over Dapper.
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        PageDto? page = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products",
            TestContext.Current.CancellationToken);

        page.ShouldNotBeNull();
        ItemDto item = page.Items.ShouldHaveSingleItem();
        item.ProductId.ShouldBe(id);
        item.Name.ShouldBe("Walnut desk");
        item.Amount.ShouldBe(19.99m);
        item.Currency.ShouldBe("EUR");
        page.NextCursor.ShouldBeNull("one row is one page");
    }

    [Fact]
    public async Task An_unreported_product_lists_a_null_level_rather_than_omitting_the_member()
    {
        // null and 0 are different facts to a screen: Inventory has said
        // nothing about this product, and the member says so rather than
        // vanishing and leaving the reader to guess between the two.
        await PublishAsync("Walnut desk", 19.99m);

        string body = await _client.GetStringAsync("/v1/catalog/products", TestContext.Current.CancellationToken);

        body.ShouldContain("\"quantityAvailable\":null");
    }

    [Fact]
    public async Task One_product_comes_back_by_its_id_without_a_token()
    {
        // Anonymous like the listing (§10.2's catalog-public), and the listing's row: the deep link's whole read.
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await _client.GetAsync(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ItemDto? item = await response.Content.ReadFromJsonAsync<ItemDto>(TestContext.Current.CancellationToken);
        item.ShouldNotBeNull();
        item.ProductId.ShouldBe(id);
        item.Name.ShouldBe("Walnut desk");
        item.Amount.ShouldBe(19.99m);
        item.Currency.ShouldBe("EUR");

        // The listing's rule for a level Inventory never reported: null, present, and not zero.
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"quantityAvailable\":null");
    }

    [Fact]
    public async Task A_products_text_per_locale_comes_back_through_the_public_and_the_own_read()
    {
        HttpResponseMessage published = await PostAsAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Walnut desk",
                Amount = 10m,
                Currency = "EUR",
                Description = "Solid walnut.\nOiled.",
                Localisations = new[]
                {
                    new { Locale = "fr-FR", Name = "Bureau en noyer", Description = (string?)null },
                    new { Locale = "de-DE", Name = "Schreibtisch aus Nussbaum", Description = (string?)"Massiv." }
                }
            },
            _seller);
        published.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        string everyone = await _client.GetStringAsync(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);
        string own = await (await GetOwnAsync(_seller, $"/{id}")).Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);

        // In locale order, whatever the order sent, so a cached read and a fresh one serialise alike.
        foreach (string body in new[] { everyone, own })
        {
            body.ShouldContain("\"description\":\"Solid walnut.\\nOiled.\"");
            body.ShouldContain(
                "\"localisations\":[{\"locale\":\"de-DE\",\"name\":\"Schreibtisch aus Nussbaum\"," +
                "\"description\":\"Massiv.\"},{\"locale\":\"fr-FR\",\"name\":\"Bureau en noyer\"," +
                "\"description\":null}]");
        }
    }

    [Theory]
    [InlineData("JPY", 1500.5, 1500)]
    [InlineData("KWD", 1.2345, 1.234)]
    public async Task A_price_keeps_its_currencys_exponent_through_storage_and_the_wire(
        string currency,
        decimal amount,
        decimal expected)
    {
        // ADR-067 from the request to the column and back: decimal(19,4) holds three places and none alike.
        HttpResponseMessage published = await PostAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Walnut desk",
                ImageKey = (string?)null,
                Amount = amount,
                Currency = currency
            },
            CatalogPermissions.Write);
        published.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        ItemDto? item = await _client.GetFromJsonAsync<ItemDto>(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);

        item.ShouldNotBeNull();
        item.Amount.ShouldBe(expected);
        item.Currency.ShouldBe(currency);
    }

    [Fact]
    public async Task An_unknown_product_id_is_a_404_carrying_its_code()
    {
        await PublishAsync("Walnut desk");

        HttpResponseMessage response = await _client.GetAsync(
            $"/v1/catalog/products/{Guid.CreateVersion7()}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");

        // The code is what separates this 404 from a route that matched nothing (§10.5).
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.not_found\"");
    }

    /// <summary>A price change as a caller holding <paramref name="permissions"/>, or none when null.</summary>
    private Task<HttpResponseMessage> ChangePriceAsync(Guid id, object body, string? permissions, Guid? caller = null)
    {
        HttpRequestMessage request = new(HttpMethod.Put, $"/v1/catalog/products/{id}/price")
        {
            Content = JsonContent.Create(body)
        };

        if (permissions is not null)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, (caller ?? _seller).ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_price_change_is_a_204_and_the_read_returns_the_new_price()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await ChangePriceAsync(
            id,
            new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" },
            CatalogPermissions.Write);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ItemDto? item = await _client.GetFromJsonAsync<ItemDto>(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);
        item.ShouldNotBeNull();
        item.Amount.ShouldBe(24.50m);
    }

    [Fact]
    public async Task A_stale_repeat_of_a_price_change_replays_rather_than_restoring_the_old_price()
    {
        // Why the endpoint is keyed rather than convergent (ADR-058): the retry of the first change arrives after
        // the second, and a convergent endpoint would put the first price back.
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        object first = new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" };
        object second = new { CommandId = Guid.CreateVersion7(), Amount = 29.00m, Currency = "EUR" };

        foreach (object change in new[] { first, second, first })
        {
            HttpResponseMessage response = await ChangePriceAsync(id, change, CatalogPermissions.Write);
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await fixture.ScalarAsync<decimal>("SELECT Value = PriceAmount FROM catalog.Products WHERE Id = {0}", id))
            .ShouldBe(29.00m, "the stale repeat was answered from its key, not applied again");
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("catalog:read", HttpStatusCode.Forbidden)]
    public async Task A_price_change_needs_catalog_write(string? permissions, HttpStatusCode expected)
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await ChangePriceAsync(
            id,
            new { CommandId = Guid.CreateVersion7(), Amount = 1m, Currency = "EUR" },
            permissions);

        response.StatusCode.ShouldBe(expected);
        (await fixture.ScalarAsync<decimal>("SELECT Value = PriceAmount FROM catalog.Products WHERE Id = {0}", id))
            .ShouldBe(19.99m, "a refused request must not reach the handler");
    }

    [Fact]
    public async Task A_price_in_another_currency_is_a_422_carrying_its_code()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await ChangePriceAsync(
            id,
            new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "USD" },
            CatalogPermissions.Write);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.currency_fixed\"");
    }

    [Fact]
    public async Task A_price_change_for_an_unknown_product_is_a_404()
    {
        HttpResponseMessage response = await ChangePriceAsync(
            Guid.CreateVersion7(),
            new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" },
            CatalogPermissions.Write);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Another_sellers_price_change_is_a_404_that_changes_nothing()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await ChangePriceAsync(
            id,
            new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" },
            CatalogPermissions.Write,
            caller: Guid.CreateVersion7());

        // A 404, not a 403, which would confirm the product exists (ADR-074, §11.4).
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fixture.ScalarAsync<decimal>("SELECT Value = PriceAmount FROM catalog.Products WHERE Id = {0}", id))
            .ShouldBe(19.99m);
    }

    private sealed record OwnDetailDto(
        Guid ProductId,
        string Name,
        decimal Amount,
        DateTimeOffset? WithdrawnAt,
        string? ExternalId,
        string? AccountingName,
        int MinimumRemainingShelfLifeDays,
        string[] Barcodes,
        string? TaxCategory);

    /// <summary>A body put under the product, as <paramref name="caller"/> holding those permissions.</summary>
    private async Task<HttpResponseMessage> PutAsync(
        Guid id,
        string path,
        object body,
        Guid? caller = null,
        string permissions = CatalogPermissions.Write)
    {
        using HttpRequestMessage request = new(HttpMethod.Put, $"/v1/catalog/products/{id}/{path}")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add(TestAuthHandler.UserHeader, (caller ?? _seller).ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task What_a_seller_sets_on_a_product_its_own_read_answers_and_the_public_one_does_not()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage identified = await PutAsync(
            id,
            "identifiers",
            new
            {
                CommandId = Guid.CreateVersion7(),
                ExternalId = "000-1742",
                AccountingName = "DESK WAL",
                Barcodes = new List<string> { "2", "1" }
            });
        HttpResponseMessage margin = await PutAsync(
            id,
            "minimum-remaining-shelf-life",
            new { CommandId = Guid.CreateVersion7(), Days = 5 });
        HttpResponseMessage taxed = await PutAsync(
            id,
            "tax-category",
            new { CommandId = Guid.CreateVersion7(), TaxCategory = "reduced" });
        HttpResponseMessage retaxed = await PutAsync(
            id,
            "tax-category",
            new { CommandId = Guid.CreateVersion7(), TaxCategory = "standard" });

        taxed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        retaxed.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        identified.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        margin.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage own = await GetOwnAsync(_seller, $"/{id}");
        own.StatusCode.ShouldBe(HttpStatusCode.OK);
        OwnDetailDto detail = (await own.Content
            .ReadFromJsonAsync<OwnDetailDto>(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        detail.ProductId.ShouldBe(id);
        detail.Name.ShouldBe("Walnut desk");
        detail.Amount.ShouldBe(10m);
        detail.WithdrawnAt.ShouldBeNull();
        detail.ExternalId.ShouldBe("000-1742");
        detail.AccountingName.ShouldBe("DESK WAL");
        detail.MinimumRemainingShelfLifeDays.ShouldBe(5);
        detail.Barcodes.ShouldBe(["1", "2"]);
        detail.TaxCategory.ShouldBe("reduced");

        string everyone = await _client.GetStringAsync(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);
        everyone.ShouldNotContain("DESK WAL");
        everyone.ShouldNotContain("000-1742");
    }

    private sealed record PerMeasureBody(decimal Amount, string Currency, string Per);

    private sealed record AttributesBody(
        string? Brand,
        string? Composition,
        decimal? NetContentAmount,
        string? NetContentUnit,
        int? ShelfLifeDays,
        PerMeasureBody? PricePerKilogramOrLitre);

    [Fact]
    public async Task The_attributes_a_seller_sets_reach_both_reads_and_the_page_prices_a_kilogram()
    {
        HttpResponseMessage published = await PublishAsync("Walnut oil");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage set = await PutAsync(
            id,
            "attributes",
            new
            {
                CommandId = Guid.CreateVersion7(),
                Brand = "Hollow Oak",
                Composition = "Cold-pressed walnut oil.",
                NetContentAmount = 250m,
                NetContentUnit = "GRM",
                ShelfLifeDays = 365
            });

        set.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        AttributesBody expected = new("Hollow Oak", "Cold-pressed walnut oil.", 250m, "GRM", 365, null);
        AttributesBody own = (await (await GetOwnAsync(_seller, $"/{id}")).Content
            .ReadFromJsonAsync<AttributesBody>(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        own.ShouldBe(expected);
        AttributesBody page = (await _client.GetFromJsonAsync<AttributesBody>(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();
        page.ShouldBe(expected with { PricePerKilogramOrLitre = new PerMeasureBody(40m, "EUR", "KGM") });
    }

    private sealed record GalleryImageBody(string Key, string Url);

    private sealed record OwnGalleryBody(IReadOnlyList<GalleryImageBody> Gallery);

    private sealed record PageGalleryBody(IReadOnlyList<string> Gallery);

    [Fact]
    public async Task The_gallery_a_seller_sets_reaches_both_reads_in_order_and_an_omitted_one_is_a_400()
    {
        fixture.Factory.ImageStore.Reset();
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        Guid image = Guid.CreateVersion7();
        string upload = ProductImageKeys.UploadKey(_seller, image, "webp");
        fixture.Factory.ImageStore.Upload(upload);

        HttpResponseMessage set = await PutAsync(
            id,
            "gallery",
            new { CommandId = Guid.CreateVersion7(), ImageKeys = new[] { upload } });

        set.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string key = ProductImageKeys.ProductKey(_seller, image, "webp");
        string url = $"{FakeProductImageStore.PublicBase}/{key}";
        OwnGalleryBody own = (await (await GetOwnAsync(_seller, $"/{id}")).Content
            .ReadFromJsonAsync<OwnGalleryBody>(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        own.Gallery.ShouldBe([new GalleryImageBody(key, url)]);
        PageGalleryBody page = (await _client.GetFromJsonAsync<PageGalleryBody>(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();
        page.Gallery.ShouldBe([url], "the page shows the URL and not the key a write names");

        HttpResponseMessage omitted = await PutAsync(id, "gallery", new { CommandId = Guid.CreateVersion7() });
        omitted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await omitted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("ImageKeys");
    }

    [Fact]
    public async Task A_net_content_with_no_unit_is_a_400_on_its_field()
    {
        HttpResponseMessage published = await PublishAsync("Walnut oil");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await PutAsync(
            id,
            "attributes",
            new { CommandId = Guid.CreateVersion7(), NetContentAmount = 250m });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("NetContentUnit");
    }

    [Fact]
    public async Task A_bound_products_price_change_is_a_422_that_names_the_owner()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        (await PutAsync(
                id,
                "identifiers",
                new { CommandId = Guid.CreateVersion7(), ExternalId = "000-1742", Barcodes = Array.Empty<string>() }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage response = await PutAsync(
            id,
            "price",
            new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.owned_by_source\"");
        body.ShouldContain("external system");
    }

    [Theory]
    [InlineData("identifiers")]
    [InlineData("minimum-remaining-shelf-life")]
    [InlineData("tax-category")]
    public async Task A_body_that_omits_what_it_sets_is_a_400_and_not_an_empty_value(string path)
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await PutAsync(id, path, new { CommandId = Guid.CreateVersion7() });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_own_read_of_another_sellers_product_is_the_404_an_unknown_one_is()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        (await GetOwnAsync(Guid.CreateVersion7(), $"/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetOwnAsync(_seller, $"/{Guid.CreateVersion7()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _client.GetAsync($"/v1/catalog/products/mine/{id}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private sealed record OwnPageDto(List<OwnItemDto> Items, string? NextCursor);

    private sealed record OwnItemDto(Guid ProductId, string Name, DateTimeOffset? WithdrawnAt);

    /// <summary>A withdrawal as a caller holding <paramref name="permissions"/>, or as nobody when null.</summary>
    private Task<HttpResponseMessage> WithdrawAsync(
        Guid id,
        string? permissions = CatalogPermissions.Write,
        Guid? caller = null,
        Guid? commandId = null)
    {
        HttpRequestMessage request = new(HttpMethod.Post, $"/v1/catalog/products/{id}/withdrawal")
        {
            Content = JsonContent.Create(new { CommandId = commandId ?? Guid.CreateVersion7() })
        };

        if (permissions is not null)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, (caller ?? _seller).ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The caller's own list, as <paramref name="caller"/> holding <c>catalog:write</c>.</summary>
    private Task<HttpResponseMessage> GetOwnAsync(Guid caller, string query = "")
    {
        HttpRequestMessage request = new(HttpMethod.Get, $"/v1/catalog/products/mine{query}");
        request.Headers.Add(TestAuthHandler.UserHeader, caller.ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, CatalogPermissions.Write);

        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_withdrawal_is_a_204_that_hides_the_product_from_both_public_reads()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        await PublishAsync("Oak shelf");

        HttpResponseMessage response = await WithdrawAsync(id);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // ADR-074: a withdrawn product is the same 404 as an unknown one, and the listing no longer holds it.
        HttpResponseMessage one = await _client.GetAsync(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);
        one.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        string body = await one.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.not_found\"");

        PageDto? page = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products",
            TestContext.Current.CancellationToken);
        page.ShouldNotBeNull();
        page.Items.Select(i => i.Name).ShouldBe(["Oak shelf"]);
    }

    /// <summary>A body posted under the products, as the seller holding <c>catalog:write</c>.</summary>
    private async Task<HttpResponseMessage> PostAsSellerAsync(string path, object body)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"/v1/catalog/products/{path}")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add(TestAuthHandler.UserHeader, _seller.ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, CatalogPermissions.Write);

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private sealed record OwnDraftDto(
        Guid ProductId,
        decimal? Amount,
        string Status,
        bool SuspendedByOperator,
        bool SuspendedBySource);

    [Fact]
    public async Task A_draft_is_in_neither_public_read_until_its_seller_prices_and_publishes_it()
    {
        HttpResponseMessage drafted =
            await PostAsSellerAsync("drafts", new { CommandId = Guid.CreateVersion7(), Name = "Walnut desk" });
        drafted.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await drafted.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        await PublishAsync("Oak shelf");

        HttpResponseMessage one = await _client.GetAsync(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);
        one.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        string body = await one.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.not_found\"");

        PageDto? page = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products",
            TestContext.Current.CancellationToken);
        page.ShouldNotBeNull();
        page.Items.Select(i => i.Name).ShouldBe(["Oak shelf"]);

        // The seller's own read keeps it, with no price yet (ADR-293).
        OwnDraftDto draft = (await (await GetOwnAsync(_seller, $"/{id}")).Content
            .ReadFromJsonAsync<OwnDraftDto>(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        draft.Status.ShouldBe("Draft");
        draft.Amount.ShouldBeNull();

        HttpResponseMessage unpriced =
            await PostAsSellerAsync($"{id}/publication", new { CommandId = Guid.CreateVersion7() });
        unpriced.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await unpriced.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("\"code\":\"product.price_missing\"");

        (await PutAsync(id, "price", new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PostAsSellerAsync($"{id}/publication", new { CommandId = Guid.CreateVersion7() }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await _client.GetAsync($"/v1/catalog/products/{id}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Each_suspension_has_a_route_of_its_own_and_a_bound_products_source_route_names_the_owner()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        // An operator, who sells nothing, under catalog:admin alone: the route checks no owner (ADR-301).
        (await PutAsync(
                id,
                "suspensions/operator",
                new { CommandId = Guid.CreateVersion7(), Suspended = true },
                Guid.CreateVersion7(),
                CatalogPermissions.Admin))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        OwnDraftDto own = (await (await GetOwnAsync(_seller, $"/{id}")).Content
            .ReadFromJsonAsync<OwnDraftDto>(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        own.SuspendedByOperator.ShouldBeTrue();

        (await PutAsync(
                id,
                "identifiers",
                new { CommandId = Guid.CreateVersion7(), ExternalId = "000-1742", Barcodes = Array.Empty<string>() }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        HttpResponseMessage source =
            await PutAsync(id, "suspensions/source", new { CommandId = Guid.CreateVersion7(), Suspended = true });

        source.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await source.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("\"code\":\"product.owned_by_source\"");
        (await PutAsync(id, "suspensions/source", new { CommandId = Guid.CreateVersion7() }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void The_operators_claim_the_handler_asks_is_the_one_its_route_requires()
    {
        // Two spellings of one name, since Application cannot reference Api (§11.4): this is what keeps them one.
        SetSuspensionHandler.OperatorPermission.ShouldBe(CatalogPermissions.Admin);
    }

    [Fact]
    public async Task The_operators_route_refuses_the_seller_whose_product_it_is()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        // catalog:write is the seller's, so it reaches the source's flag and never the operator's (ADR-301).
        (await PutAsync(id, "suspensions/operator", new { CommandId = Guid.CreateVersion7(), Suspended = true }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PutAsync(
                id,
                "suspensions/source",
                new { CommandId = Guid.CreateVersion7(), Suspended = true },
                Guid.CreateVersion7(),
                CatalogPermissions.Admin))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        OwnDraftDto own = (await (await GetOwnAsync(_seller, $"/{id}")).Content
            .ReadFromJsonAsync<OwnDraftDto>(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        own.SuspendedByOperator.ShouldBeFalse();
        own.SuspendedBySource.ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_withdrawal_is_a_422_carrying_its_code()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        (await WithdrawAsync(id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage response = await WithdrawAsync(id);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.withdrawn\"");
    }

    [Fact]
    public async Task A_repeat_of_the_same_withdrawal_replays_its_204()
    {
        // Why the endpoint is keyed (ADR-058): a retry of a withdrawal that succeeded must not read as a refusal.
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        var commandId = Guid.CreateVersion7();

        (await WithdrawAsync(id, commandId: commandId)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await WithdrawAsync(id, commandId: commandId)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Another_sellers_withdrawal_is_a_404_that_leaves_the_product_on_sale()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await WithdrawAsync(id, caller: Guid.CreateVersion7());

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _client.GetAsync($"/v1/catalog/products/{id}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("catalog:read", HttpStatusCode.Forbidden)]
    public async Task A_withdrawal_needs_catalog_write(string? permissions, HttpStatusCode expected)
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);

        HttpResponseMessage response = await WithdrawAsync(id, permissions);

        response.StatusCode.ShouldBe(expected);
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM catalog.Products
                WHERE Id = {0}
                    AND WithdrawnAt IS NULL
                """,
                id))
            .ShouldBe(1, "a refused request must not reach the handler");
    }

    [Fact]
    public async Task A_withdrawn_products_price_change_is_a_422_carrying_its_code()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        (await WithdrawAsync(id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage response = await ChangePriceAsync(
            id,
            new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" },
            CatalogPermissions.Write);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"code\":\"product.withdrawn\"");
    }

    [Fact]
    public async Task The_own_list_holds_the_callers_products_withdrawn_ones_included_and_no_one_elses()
    {
        HttpResponseMessage desk = await PublishAsync("Walnut desk");
        Guid deskId = await desk.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        await PublishAsync("Oak shelf");
        await PostAsAsync(
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Pine stool",
                ImageKey = (string?)null,
                Amount = 5m,
                Currency = "EUR"
            },
            Guid.CreateVersion7());
        (await WithdrawAsync(deskId)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage response = await GetOwnAsync(_seller);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        OwnPageDto? page =
            await response.Content.ReadFromJsonAsync<OwnPageDto>(TestContext.Current.CancellationToken);
        page.ShouldNotBeNull();

        // Newest first, the seller from the principal and never a parameter (§11.4).
        page.Items.Select(i => i.Name).ShouldBe(["Oak shelf", "Walnut desk"]);
        page.Items.Single(i => i.ProductId == deskId).WithdrawnAt.ShouldNotBeNull();
        page.Items.Single(i => i.Name == "Oak shelf").WithdrawnAt.ShouldBeNull();
    }

    [Fact]
    public async Task The_own_list_pages_forward_with_the_returned_cursor()
    {
        await PublishAsync("First");
        await PublishAsync("Second");
        await PublishAsync("Third");

        OwnPageDto? first = await (await GetOwnAsync(_seller, "?limit=2")).Content
            .ReadFromJsonAsync<OwnPageDto>(TestContext.Current.CancellationToken);
        first.ShouldNotBeNull();
        first.Items.Select(i => i.Name).ShouldBe(["Third", "Second"]);
        first.NextCursor.ShouldNotBeNull();

        OwnPageDto? second = await (await GetOwnAsync(_seller, $"?limit=2&cursor={first.NextCursor}")).Content
            .ReadFromJsonAsync<OwnPageDto>(TestContext.Current.CancellationToken);
        second.ShouldNotBeNull();
        second.Items.Select(i => i.Name).ShouldBe(["First"]);
        second.NextCursor.ShouldBeNull();
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("catalog:read", HttpStatusCode.Forbidden)]
    public async Task The_own_list_needs_catalog_write(string? permissions, HttpStatusCode expected)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/catalog/products/mine");
        if (permissions is not null)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, _seller.ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        HttpResponseMessage response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(expected);
    }

    [Fact]
    public async Task The_own_list_of_a_caller_whose_subject_is_not_a_guid_is_empty()
    {
        await PublishAsync("Walnut desk");
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/catalog/products/mine");
        request.Headers.Add(TestAuthHandler.UserHeader, "service-account-1");
        request.Headers.Add(TestAuthHandler.PermissionsHeader, CatalogPermissions.Write);

        HttpResponseMessage response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument page = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        page.RootElement.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_caller_whose_subject_is_not_a_guid_gets_the_404_another_seller_does_from_both_writes()
    {
        HttpResponseMessage published = await PublishAsync("Walnut desk", 19.99m);
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        using HttpRequestMessage price = new(HttpMethod.Put, $"/v1/catalog/products/{id}/price")
        {
            Content = JsonContent.Create(new { CommandId = Guid.CreateVersion7(), Amount = 24.50m, Currency = "EUR" })
        };
        using HttpRequestMessage withdrawal = new(HttpMethod.Post, $"/v1/catalog/products/{id}/withdrawal")
        {
            Content = JsonContent.Create(new { CommandId = Guid.CreateVersion7() })
        };

        foreach (HttpRequestMessage request in new[] { price, withdrawal })
        {
            request.Headers.Add(TestAuthHandler.UserHeader, "service-account-1");
            request.Headers.Add(TestAuthHandler.PermissionsHeader, CatalogPermissions.Write);

            HttpResponseMessage response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
                .ShouldContain("\"code\":\"product.not_found\"");
        }

        ItemDto? item = await _client.GetFromJsonAsync<ItemDto>(
            $"/v1/catalog/products/{id}",
            TestContext.Current.CancellationToken);
        item.ShouldNotBeNull().Amount.ShouldBe(19.99m);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_one_product_read()
    {
        // The document is not anonymous (§11.4), so this caller is named.
        using HttpRequestMessage request = new(HttpMethod.Get, "/openapi/v1.json");
        request.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        HttpResponseMessage response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // Scoped to the GET operation: other operations declare a 404, which a document-wide search would find.
        document.RootElement
            .GetProperty("paths")
            .GetProperty("/v1/catalog/products/{id}")
            .GetProperty("get")
            .GetProperty("responses")
            .TryGetProperty("404", out _)
            .ShouldBeTrue("GetProduct documents its 404");
    }

    [Fact]
    public async Task The_listing_pages_forward_with_the_returned_cursor()
    {
        // Three POSTs can share a clock tick, and the id tiebreak is not publish order, so only paging is asserted.
        List<Guid> published = [];
        string[] names = ["First", "Second", "Third"];
        foreach (string name in names)
        {
            HttpResponseMessage response = await PublishAsync(name);
            response.EnsureSuccessStatusCode();
            published.Add(await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken));
        }

        PageDto? first = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?limit=2",
            TestContext.Current.CancellationToken);

        first.ShouldNotBeNull();
        first.Items.Count.ShouldBe(2);
        first.NextCursor.ShouldNotBeNull();

        PageDto? second = await _client.GetFromJsonAsync<PageDto>(
            $"/v1/catalog/products?limit=2&cursor={Uri.EscapeDataString(first.NextCursor)}",
            TestContext.Current.CancellationToken);

        second.ShouldNotBeNull();
        second.Items.ShouldHaveSingleItem();
        second.NextCursor.ShouldBeNull();

        // No overlap, nothing skipped (ADR-016's whole point).
        Guid[] seen = [.. first.Items.Concat(second.Items).Select(i => i.ProductId)];
        seen.ShouldBeUnique();
        seen.ShouldBe(published, ignoreOrder: true);
    }

    [Fact]
    public async Task The_listing_searches_and_sorts_from_its_query_string()
    {
        foreach (string name in new[] { "Walnut lamp", "Chair", "Brass lamp" })
            (await PublishAsync(name)).EnsureSuccessStatusCode();

        PageDto? page = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?q=LAMP&sort=name",
            TestContext.Current.CancellationToken);

        page.ShouldNotBeNull();
        page.Items.Select(i => i.Name).ShouldBe(["Brass lamp", "Walnut lamp"]);
    }

    [Fact]
    public async Task An_operators_suspension_takes_a_product_out_of_the_search_until_it_is_lifted()
    {
        HttpResponseMessage published = await PublishAsync("Zirconium lamp");
        Guid id = await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
        (await FoundAsync()).ShouldBe([id]);

        // The seller's own suspension leaves it found, as ADR-392 has it.
        (await PutAsync(id, "suspensions/source", new { CommandId = Guid.CreateVersion7(), Suspended = true }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await FoundAsync()).ShouldBe([id]);

        await SuspendAsOperatorAsync(true);
        (await FoundAsync()).ShouldBeEmpty();

        await SuspendAsOperatorAsync(false);
        (await FoundAsync()).ShouldBe([id]);

        async Task<Guid[]> FoundAsync() =>
        [
            .. (await _client.GetFromJsonAsync<PageDto>(
                "/v1/catalog/products?q=zirconium",
                TestContext.Current.CancellationToken)).ShouldNotBeNull().Items.Select(i => i.ProductId)
        ];

        async Task SuspendAsOperatorAsync(bool suspended) =>
            (await PutAsync(
                id,
                "suspensions/operator",
                new { CommandId = Guid.CreateVersion7(), Suspended = suspended },
                Guid.CreateVersion7(),
                CatalogPermissions.Admin))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task The_search_reads_only_what_it_finds_at_first_and_the_rest_with_no_name_after()
    {
        foreach (string name in new[] { "Listed", "Suspended", "Withdrawn", "Drafted" })
            (await PublishAsync(name)).EnsureSuccessStatusCode();
        await fixture.ExecuteAsync(
            """
            INSERT INTO catalog.ProductLocalisations (ProductId, Locale, Name)
            SELECT p.Id, l.Locale, p.Name + l.Locale
            FROM catalog.Products p
            CROSS JOIN (VALUES ('de'), ('fr')) l (Locale);

            UPDATE catalog.Products SET SuspendedByOperator = 1 WHERE Name = N'Suspended';
            UPDATE catalog.Products SET WithdrawnAt = SYSDATETIMEOFFSET() WHERE Name = N'Withdrawn';
            UPDATE catalog.Products SET Status = 'Draft' WHERE Name = N'Drafted';
            """);

        (string, string?)[] listed = [("Listed", "Listedde"), ("Listed", "Listedfr")];
        (await ReadAsync(since: 0)).ShouldBe(listed, ignoreOrder: true);
        (await ReadAsync(since: 1)).ShouldBe([.. listed, ("", null), ("", null), ("", null)], ignoreOrder: true);

        async Task<List<(string Name, string? Localised)>> ReadAsync(long since)
        {
            await using SqlConnection connection = new(fixture.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using SqlCommand command = new(SqlProductSearch.Delta, connection);
            command.Parameters.AddWithValue("@Since", since);
            await using SqlDataReader reader =
                await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

            List<(string, string?)> rows = [];
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                rows.Add(((string)reader["Name"], reader["LocalisedName"] as string));
            return rows;
        }
    }

    [Fact]
    public async Task The_listing_names_the_query_it_corrected_and_suggestions_complete_a_prefix_without_a_token()
    {
        foreach (string name in new[] { "Walnut lamp", "Walnut chair", "Brass lamp" })
            (await PublishAsync(name)).EnsureSuccessStatusCode();

        // ADR-312: the page's own member, and the suggestions' route beside the listing's, both on catalog-public.
        CorrectedPageDto? page = await _client.GetFromJsonAsync<CorrectedPageDto>(
            "/v1/catalog/products?q=wlanut",
            TestContext.Current.CancellationToken);
        SuggestionsDto? suggestions = await _client.GetFromJsonAsync<SuggestionsDto>(
            "/v1/catalog/products/suggestions?q=WAL&limit=1",
            TestContext.Current.CancellationToken);

        page.ShouldNotBeNull();
        page.CorrectedQuery.ShouldBe("walnut");
        page.Items.Count.ShouldBe(2);
        suggestions.ShouldNotBeNull();
        suggestions.Names.ShouldBe(["Walnut chair"]);
    }

    [Fact]
    public async Task A_listed_name_holding_U_FFFE_leaves_search_and_suggestions_answering()
    {
        foreach (string name in new[] { "Quokka", "Zirconium lamp" })
            (await PublishAsync(name)).EnsureSuccessStatusCode();

        // Stored before ADR-386 refused it, so written past the validator.
        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET Name = N'Quokka' + NCHAR(0xFFFE) WHERE Name = N'Quokka';");

        PageDto? other = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?q=zirconium",
            TestContext.Current.CancellationToken);
        PageDto? named = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?q=quokka",
            TestContext.Current.CancellationToken);
        PageDto? searched = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?q=%EF%BF%BE",
            TestContext.Current.CancellationToken);
        SuggestionsDto? suggestions = await _client.GetFromJsonAsync<SuggestionsDto>(
            "/v1/catalog/products/suggestions?q=zirc%EF%BF%BE",
            TestContext.Current.CancellationToken);

        other.ShouldNotBeNull().Items.ShouldHaveSingleItem().Name.ShouldBe("Zirconium lamp");
        named.ShouldNotBeNull().Items.ShouldHaveSingleItem().Name.ShouldBe("Quokka" + '\uFFFE');
        searched.ShouldNotBeNull().Items.ShouldBeEmpty();
        suggestions.ShouldNotBeNull().Names.ShouldBe(["Zirconium lamp"]);
    }

    [Fact]
    public async Task A_suggestion_query_longer_than_a_name_is_a_field_keyed_400()
    {
        HttpResponseMessage response = await _client.GetAsync(
            "/v1/catalog/products/suggestions?q=" + new string('a', GetProductsValidator.MaxSearchLength + 1),
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"Q\"");
    }

    private sealed record CorrectedPageDto(List<ItemDto> Items, string? NextCursor, string? CorrectedQuery);

    private sealed record SuggestionsDto(List<string> Names);

    [Fact]
    public async Task An_unknown_sort_is_a_field_keyed_400()
    {
        HttpResponseMessage response = await _client.GetAsync(
            "/v1/catalog/products?sort=price",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"Sort\"");
    }

    [Fact]
    public async Task An_empty_search_and_an_empty_sort_ask_for_neither()
    {
        (await PublishAsync("Chair")).EnsureSuccessStatusCode();

        PageDto? page = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?q=&sort=",
            TestContext.Current.CancellationToken);

        page.ShouldNotBeNull();
        page.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_cursor_reused_under_another_sort_is_a_400_on_the_cursor()
    {
        foreach (string name in new[] { "A", "B", "C" })
            (await PublishAsync(name)).EnsureSuccessStatusCode();

        PageDto? first = await _client.GetFromJsonAsync<PageDto>(
            "/v1/catalog/products?limit=1",
            TestContext.Current.CancellationToken);
        first.ShouldNotBeNull();
        first.NextCursor.ShouldNotBeNull();

        HttpResponseMessage response = await _client.GetAsync(
            $"/v1/catalog/products?limit=1&sort=name&cursor={Uri.EscapeDataString(first.NextCursor)}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("\"Cursor\"");
    }

    [Fact]
    public async Task The_openapi_document_describes_the_listings_search_sort_category_and_locale()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/openapi/v1.json");
        request.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        HttpResponseMessage response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        string[] parameters =
        [
            .. document.RootElement
                .GetProperty("paths")
                .GetProperty("/v1/catalog/products")
                .GetProperty("get")
                .GetProperty("parameters")
                .EnumerateArray()
                .Select(p => p.GetProperty("name").GetString()!)
        ];
        parameters.ShouldBe(["cursor", "q", "sort", "category", "locale", "limit"], ignoreOrder: true);
    }
}
