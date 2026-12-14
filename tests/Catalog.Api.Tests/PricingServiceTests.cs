using System.Net.Http.Json;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Catalog.Infrastructure.Persistence;
using Catalog.Infrastructure.Persistence.Migrations;
using Catalog.Pricing.V1;
using Catalog.TestSupport;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using PricingGrpc = Catalog.Pricing.V1.Pricing;

namespace Catalog.Api.Tests;

/// <summary>§9.7's server half over the real pipeline, from authentication to Dapper on a real database.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PricingServiceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private HttpClient _client = null!;
    private GrpcChannel _channel = null!;

    public async ValueTask InitializeAsync()
    {
        _client = fixture.Factory.CreateClient();
        _channel = GrpcChannel.ForAddress(
            fixture.Factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = fixture.Factory.Server.CreateHandler() });

        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        _client.Dispose();

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// A client-credentials principal (§11.3), per call rather than on the channel, so a call can arrive without it.
    /// </summary>
    private static Metadata Authenticated() =>
        [new Metadata.Entry(TestAuthHandler.UserHeader, "service-account-web-bff")];

    private PricingGrpc.PricingClient Pricing => new(_channel);

    private async Task<Guid> PublishAsync(string name, decimal amount, string currency)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/v1/catalog/products")
        {
            Content = JsonContent.Create(new
            {
                // Fresh per call: two publishes under one CommandId would
                // replay the first id rather than creating a second product.
                CommandId = Guid.CreateVersion7(),
                Name = name,
                ImageKey = (string?)null,
                Amount = amount,
                Currency = currency
            })
        };

        request.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, CatalogPermissions.Write);

        HttpResponseMessage response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task It_prices_the_products_it_is_asked_about()
    {
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");
        Guid desk = await PublishAsync("Desk", 120.50m, "GBP");

        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add(chair.ToString());
        request.ProductId.Add(desk.ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        reply.Price.Count.ShouldBe(2);

        // The invariant text pricing.proto specifies, not parsed back; the trailing zeros are decimal(19,4)'s
        // scale (§7.2), which is why a consumer parses the field rather than comparing it.
        reply.Price
            .Single(p => p.ProductId == chair.ToString())
            .Amount
            .ShouldBe("49.9900");
    }

    [Fact]
    public async Task Each_price_says_what_it_is_the_price_of()
    {
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");
        Product beans = Product.Publish(
            "Arabica beans",
            null,
            Money.Of(18.00m, "GBP"),
            DateTimeOffset.UtcNow,
            null,
            "KGM",
            0.25m,
            0.1m);

        // Past the endpoint, which refuses a measured product for now (ADR-268).
        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.Add(beans);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add(chair.ToString());
        request.ProductId.Add(beans.Id.Value.ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        // Invariant text at each column's scale, as the amount's is.
        ProductPrice piece = reply.Price.Single(p => p.ProductId == chair.ToString());
        (piece.Unit, piece.QuantityStep, piece.QuantityTolerance).ShouldBe(("C62", "1.000", "0.0000"));

        ProductPrice measured = reply.Price.Single(p => p.ProductId == beans.Id.Value.ToString());
        (measured.Unit, measured.QuantityStep, measured.QuantityTolerance).ShouldBe(("KGM", "0.250", "0.1000"));
    }

    [Fact]
    public async Task A_lower_case_currency_prices_the_same_products()
    {
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");

        GetPricesRequest request = new() { Currency = "gbp" };
        request.ProductId.Add(chair.ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        // The request shape only: under the fixture's case-insensitive collation this holds without the handler's
        // ToUpperInvariant, which the test below holds.
        reply.Price.Single().Currency.ShouldBe("GBP");
    }

    /// <summary>
    /// The same request against a case-sensitive column, the one configuration where the normalisation acts.
    /// </summary>
    [Fact]
    public async Task A_lower_case_currency_matches_under_a_case_sensitive_collation()
    {
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");

        // Read rather than assumed, so the restore returns the column to whatever the server had.
        string original = await CurrencyCollationAsync();

        await SetCurrencyCollationAsync("Latin1_General_CS_AS");

        try
        {
            GetPricesRequest request = new() { Currency = "gbp" };
            request.ProductId.Add(chair.ToString());

            GetPricesReply reply = await Pricing.GetPricesAsync(
                request,
                Authenticated(),
                cancellationToken: TestContext.Current.CancellationToken);

            // Without the handler's ToUpperInvariant this is empty, the same answer an unknown product gets.
            reply.Price.Single().Currency.ShouldBe("GBP");
        }
        finally
        {
            await SetCurrencyCollationAsync(original);
        }
    }

    /// <summary>The collation <c>PriceCurrency</c> currently carries.</summary>
    private Task<string> CurrencyCollationAsync() =>
        fixture.ScalarAsync<string>(
            // Value, and no terminator: ScalarAsync's SqlQueryRaw wraps this as a subquery and reads that column.
            """
            SELECT Value = collation_name
            FROM sys.columns
            WHERE object_id = OBJECT_ID('catalog.Products')
                AND name = 'PriceCurrency'
            """);

    /// <summary>
    /// Re-declares <c>PriceCurrency</c> whole, its nullability included, between the listing indexes' two shapes
    /// and without the price's check, since an index including the column and a check naming it refuse the alter.
    /// </summary>
    private async Task SetCurrencyCollationAsync(string collation) =>
        await fixture.ExecuteAsync(
            CoverProductListingIndexes.Uncovered
            + AddCategories.Uncovered
            + $"ALTER TABLE catalog.Products DROP CONSTRAINT {ProductConfiguration.PublishedHasPrice};"
            + $"ALTER TABLE catalog.Products ALTER COLUMN PriceCurrency nvarchar(3) COLLATE {collation} NULL;"
            + $"ALTER TABLE catalog.Products ADD CONSTRAINT {ProductConfiguration.PublishedHasPrice} "
            + $"CHECK ({ProductConfiguration.PublishedHasPriceSql});"
            + AddProductDraftsAndSuspensions.Covered
            + IncludeQuantityStepInListingIndexes.Covered);

    [Fact]
    public async Task A_product_priced_in_another_currency_is_absent_rather_than_zero()
    {
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");

        GetPricesRequest request = new() { Currency = "USD" };
        request.ProductId.Add(chair.ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        // Absent, never zero: a zero-amount entry would be a free product,
        // which is a different fact (pricing.proto).
        reply.Price.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_product_is_simply_absent()
    {
        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add(Guid.CreateVersion7().ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        reply.Price.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_withdrawn_product_is_absent_as_an_unknown_one_is()
    {
        // ADR-074: Ordering will not price it either (§6.6), so a quote that did would promise an order it refuses.
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");
        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET WithdrawnAt = SYSDATETIMEOFFSET() WHERE Id = {0}",
            chair);

        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add(chair.ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        reply.Price.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_draft_is_absent_as_an_unknown_one_is()
    {
        // ADR-292: a draft raised no event, so Ordering holds no price for it and a quote would promise a refusal.
        Guid chair = await PublishAsync("Chair", 49.99m, "GBP");
        await fixture.ExecuteAsync("UPDATE catalog.Products SET Status = N'Draft' WHERE Id = {0}", chair);

        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add(chair.ToString());

        GetPricesReply reply = await Pricing.GetPricesAsync(
            request,
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

        reply.Price.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_search_prices_its_newest_matches_up_to_the_limit_and_no_other_product()
    {
        await PublishAsync("Walnut lamp", 30.00m, "GBP");
        Guid chair = await PublishAsync("Walnut chair", 49.99m, "GBP");
        await PublishAsync("Walnut shelf", 25.00m, "EUR");
        Guid withdrawn = await PublishAsync("Walnut stool", 15.00m, "GBP");
        await PublishAsync("Brass lamp", 20.00m, "GBP");
        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET WithdrawnAt = SYSDATETIMEOFFSET() WHERE Id = {0}",
            withdrawn);

        // Two newer matches are passed over, one priced in another currency and one withdrawn, before the limit counts.
        SearchPricesReply first = await SearchAsync("walnut", "gbp", 1);
        SearchPricesReply all = await SearchAsync(" Walnut ", "GBP", int.MaxValue);
        SearchPricesReply unset = await SearchAsync("walnut", "GBP", 0);

        first.Price.ShouldHaveSingleItem().ProductId.ShouldBe(chair.ToString());
        first.Price[0].Amount.ShouldBe("49.9900");
        all.Price.Select(p => p.Name).ShouldBe(["Walnut chair", "Walnut lamp"]);
        all.HasCorrectedQuery.ShouldBeFalse();
        unset.Price.ShouldHaveSingleItem("a limit is clamped and never refused");
    }

    [Fact]
    public async Task A_search_names_the_query_it_corrected()
    {
        await PublishAsync("Walnut lamp", 30.00m, "GBP");

        SearchPricesReply reply = await SearchAsync("wlanut", "GBP", 10);

        reply.CorrectedQuery.ShouldBe("walnut");
        reply.Price.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("", "GBP", "Search")]
    [InlineData(" ", "GBP", "Search")]
    [InlineData("lamp", "pounds", "Currency")]
    public async Task A_search_out_of_bounds_is_InvalidArgument_and_names_its_field(
        string query,
        string currency,
        string field)
    {
        RpcException thrown = await Should.ThrowAsync<RpcException>(() => SearchAsync(query, currency, 10));

        thrown.StatusCode.ShouldBe(StatusCode.InvalidArgument);
        thrown.Status.Detail.ShouldContain(field);
    }

    [Fact]
    public async Task A_search_longer_than_a_name_is_InvalidArgument()
    {
        string query = new('a', Application.Products.GetProducts.GetProductsValidator.MaxSearchLength + 1);

        RpcException thrown = await Should.ThrowAsync<RpcException>(() => SearchAsync(query, "GBP", 10));

        thrown.StatusCode.ShouldBe(StatusCode.InvalidArgument);
    }

    private async Task<SearchPricesReply> SearchAsync(string query, string currency, int limit) =>
        await Pricing.SearchPricesAsync(
            new SearchPricesRequest { Query = query, Currency = currency, Limit = limit },
            Authenticated(),
            cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_anonymous_caller_is_refused()
    {
        GetPricesRequest request = new() { Currency = "GBP" };

        // No principal, which is what makes §11.5's client credentials load-bearing rather than ceremonial.
        RpcException thrown = await Should.ThrowAsync<RpcException>(
            () => Pricing
                .GetPricesAsync(request, cancellationToken: TestContext.Current.CancellationToken)
                .ResponseAsync);

        thrown.StatusCode.ShouldBe(StatusCode.Unauthenticated);
    }

    [Fact]
    public async Task A_malformed_product_id_is_InvalidArgument()
    {
        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add("not-a-guid");

        RpcException thrown = await Should.ThrowAsync<RpcException>(
            () => Pricing
                .GetPricesAsync(
                    request,
                    Authenticated(),
                    cancellationToken: TestContext.Current.CancellationToken)
                .ResponseAsync);

        thrown.StatusCode.ShouldBe(StatusCode.InvalidArgument);

        // The index, and deliberately not the value: it is a caller-supplied
        // string arriving in a message that reaches the logs, and §13.4's
        // redactor cannot see a value interpolated into one.
        thrown.Status.Detail.ShouldContain("product_id[0]");
        thrown.Status.Detail.ShouldNotContain("not-a-guid");
    }

    [Theory]
    [InlineData("11111111111111111111111111111111")]
    [InlineData("{11111111-1111-1111-1111-111111111111}")]
    [InlineData("(11111111-1111-1111-1111-111111111111)")]
    public async Task A_non_canonical_guid_is_refused(string productId)
    {
        GetPricesRequest request = new() { Currency = "GBP" };
        request.ProductId.Add(productId);

        RpcException thrown = await Should.ThrowAsync<RpcException>(
            () => Pricing
                .GetPricesAsync(
                    request,
                    Authenticated(),
                    cancellationToken: TestContext.Current.CancellationToken)
                .ResponseAsync);

        // pricing.proto says "GUIDs in their canonical text form", and Guid.TryParse accepts these spellings too.
        thrown.StatusCode.ShouldBe(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Too_many_products_is_InvalidArgument_rather_than_Unknown()
    {
        GetPricesRequest request = new() { Currency = "GBP" };

        for (int i = 0; i <= Application.Products.GetPrices.GetPricesValidator.MaxProductIds; i++)
            request.ProductId.Add(Guid.CreateVersion7().ToString());

        RpcException thrown = await Should.ThrowAsync<RpcException>(
            () => Pricing
                .GetPricesAsync(
                    request,
                    Authenticated(),
                    cancellationToken: TestContext.Current.CancellationToken)
                .ResponseAsync);

        // ValidationInterceptor's job: untranslated this is Unknown, which the BFF maps to a 500.
        thrown.StatusCode.ShouldBe(StatusCode.InvalidArgument);
        thrown.Status.Detail.ShouldContain("ProductIds");
    }
}
