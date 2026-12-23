using Catalog.Application.Products.GetProduct;
using Catalog.Application.Products.GetProducts;
using Catalog.Domain.Categories;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.Application;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>§6.5's and ADR-016's pagination, ADR-073's search and sort over it, and ADR-298's category.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class GetProductsHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Base = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Seeds through the aggregate and the DbContext (§12.4), with the PublishedAt each row names.</summary>
    private async Task<List<Product>> SeedAsync(params (string Name, DateTimeOffset PublishedAt)[] rows)
    {
        List<Product> products =
            [.. rows.Select(r => Product.Publish(r.Name, null, Money.Of(10m, "EUR"), r.PublishedAt))];

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.AddRange(products);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return products;
    }

    private async Task<ProductListPage> QueryAsync(
        string? cursor,
        int limit,
        string? q = null,
        string? sort = null,
        Guid? category = null,
        string? locale = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        return await dispatcher.QueryAsync(
            new GetProductsQuery(cursor, limit, q, sort, category, locale),
            TestContext.Current.CancellationToken);
    }

    /// <summary>Every page of one query, walked with the cursors it returns, so a skip or a repeat shows.</summary>
    private async Task<List<ProductSummaryDto>> WalkAsync(
        int limit,
        string? q = null,
        string? sort = null,
        Guid? category = null)
    {
        List<ProductSummaryDto> seen = [];
        string? cursor = null;
        do
        {
            ProductListPage page = await QueryAsync(cursor, limit, q, sort, category);
            seen.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        return seen;
    }

    [Fact]
    public async Task An_empty_catalogue_is_an_empty_page_with_no_cursor()
    {
        ProductListPage page = await QueryAsync(null, 20);

        page.Items.ShouldBeEmpty();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task Products_come_back_newest_first()
    {
        await SeedAsync(
            ("Oldest", Base),
            ("Middle", Base.AddMinutes(1)),
            ("Newest", Base.AddMinutes(2)));

        ProductListPage page = await QueryAsync(null, 20);

        string[] names = [.. page.Items.Select(i => i.Name)];
        names.ShouldBe(["Newest", "Middle", "Oldest"]);
        page.NextCursor.ShouldBeNull("the page swallowed the whole table");
    }

    [Fact]
    public async Task The_cursor_walks_every_page_and_ends_null()
    {
        await SeedAsync(
            ("Oldest", Base),
            ("Middle", Base.AddMinutes(1)),
            ("Newest", Base.AddMinutes(2)));

        ProductListPage first = await QueryAsync(null, 2);

        first.Items.Select(i => i.Name).ShouldBe(["Newest", "Middle"]);
        first.NextCursor.ShouldNotBeNull("limit + 1 saw a third row");

        ProductListPage second = await QueryAsync(first.NextCursor, 2);

        second.Items.Select(i => i.Name).ShouldBe(["Oldest"]);
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task Rows_sharing_a_publish_instant_never_straddle_the_boundary_twice()
    {
        // §6.5's tiebreaker on a three-way tie, asserted as coverage rather than a .NET sort, since SQL Server
        // orders uniqueidentifier by its own byte groups (§5.2).
        List<Product> seeded = await SeedAsync(("A", Base), ("B", Base), ("C", Base));

        ProductListPage first = await QueryAsync(null, 2);
        ProductListPage second = await QueryAsync(first.NextCursor, 2);

        first.Items.Count.ShouldBe(2);
        second.Items.ShouldHaveSingleItem();
        second.NextCursor.ShouldBeNull();

        Guid[] seen = [.. first.Items.Concat(second.Items).Select(i => i.ProductId)];
        seen.ShouldBeUnique();
        seen.ShouldBe([.. seeded.Select(p => p.Id.Value)], ignoreOrder: true);
    }

    [Fact]
    public async Task The_limit_is_clamped_server_side_at_both_ends()
    {
        int ceiling = GetProductsHandler.MaxLimit;
        await SeedAsync([.. Enumerable.Range(0, ceiling + 1).Select(i => ($"P{i}", Base.AddSeconds(i)))]);

        // A client asking for everything gets the ceiling (§6.5) …
        ProductListPage greedy = await QueryAsync(null, 100_000);
        greedy.Items.Count.ShouldBe(ceiling);
        greedy.NextCursor.ShouldNotBeNull("the row past the ceiling is the next page");

        // … and one asking for nothing still gets a page of one.
        ProductListPage stingy = await QueryAsync(null, 0);
        stingy.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_reported_product_lists_its_level_and_an_unreported_one_lists_null()
    {
        List<Product> seeded = await SeedAsync(("Reported", Base), ("Unreported", Base.AddMinutes(1)));
        Guid reported = seeded[0].Id.Value;
        Guid unreported = seeded[1].Id.Value;
        await fixture.ExecuteAsync(
            "INSERT INTO catalog.StockLevels (ProductId, QuantityAvailable, AsOf) VALUES ({0}, 4, SYSDATETIMEOFFSET())",
            reported);

        ProductListPage page = await QueryAsync(null, 20);

        page.Items.Single(p => p.ProductId == reported).QuantityAvailable.ShouldBe(4);
        page.Items.Single(p => p.ProductId == unreported).QuantityAvailable.ShouldBeNull(
            "unknown and none are different facts to a screen");
    }

    [Fact]
    public async Task A_search_matches_the_start_of_any_word_in_the_name_whatever_its_case()
    {
        await SeedAsync(
            ("Walnut desk lamp", Base),
            ("Oak DESK", Base.AddMinutes(1)),
            ("Floor lamp", Base.AddMinutes(2)));

        ProductListPage page = await QueryAsync(null, 20, q: "desk");

        page.Items.Select(i => i.Name).ShouldBe(["Oak DESK", "Walnut desk lamp"]);
    }

    [Fact]
    public async Task A_search_finds_a_name_through_a_typo_the_other_layout_and_the_other_script()
    {
        // ADR-306: each of the three is a reading of one word.
        await SeedAsync(
            ("Walnut desk lamp", Base),
            ("Молоко 3,2%", Base.AddMinutes(1)),
            ("Chair", Base.AddMinutes(2)));

        (await QueryAsync(null, 20, q: "wlanut")).Items.Select(i => i.Name).ShouldBe(["Walnut desk lamp"]);
        (await QueryAsync(null, 20, q: "vjkjrj")).Items.Select(i => i.Name).ShouldBe(["Молоко 3,2%"]);
        (await QueryAsync(null, 20, q: "moloko")).Items.Select(i => i.Name).ShouldBe(["Молоко 3,2%"]);
    }

    [Fact]
    public async Task A_searched_page_names_the_query_it_answered_where_it_corrected_one()
    {
        // ADR-312: a typo and the other layout are named; a search answered as typed, and a page with none, are not.
        await SeedAsync(("Walnut desk lamp", Base), ("Молоко 3,2%", Base.AddMinutes(1)));

        (await QueryAsync(null, 20, q: "wlanut")).CorrectedQuery.ShouldBe("walnut");
        (await QueryAsync(null, 20, q: "vjkjrj")).CorrectedQuery.ShouldBe("молоко");
        (await QueryAsync(null, 20, q: "walnut")).CorrectedQuery.ShouldBeNull();
        (await QueryAsync(null, 20)).CorrectedQuery.ShouldBeNull();
    }

    [Fact]
    public async Task A_search_finds_a_product_by_a_localised_name()
    {
        Product milk = Product.Publish(
            "Milk",
            null,
            Money.Of(1m, "EUR"),
            Base,
            localisations: [new ProductLocalisation("ru", "Молоко", null)]);
        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.Add(milk);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        ProductListPage page = await QueryAsync(null, 20, q: "молоко");

        page.Items.ShouldHaveSingleItem().ProductId.ShouldBe(milk.Id.Value);
    }

    /// <summary>Two products by name order, the first also named in <c>de</c> and <c>de-AT</c>.</summary>
    private async Task SeedLocalisedAsync()
    {
        Product cream = Product.Publish(
            "Cream",
            null,
            Money.Of(1m, "EUR"),
            Base,
            localisations:
            [
                new ProductLocalisation("de", "Sahne", null),
                new ProductLocalisation("de-AT", "Obers", null)
            ]);
        Product milk = Product.Publish("Milk", null, Money.Of(1m, "EUR"), Base.AddMinutes(1));

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.AddRange(cream, milk);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("de-AT", "Obers")]
    [InlineData("de", "Sahne")]
    [InlineData("de-CH", "Sahne")]
    [InlineData("fr", "Cream")]
    [InlineData("", "Cream")]
    [InlineData(null, "Cream")]
    public async Task A_row_is_named_in_the_locale_else_its_language_else_as_the_product_is(
        string? locale,
        string expected)
    {
        await SeedLocalisedAsync();

        ProductListPage listed = await QueryAsync(null, 20, sort: ProductSort.Name, locale: locale);
        ProductListPage searched = await QueryAsync(null, 20, q: "cream", locale: locale);

        listed.Items.Select(i => i.Name).ShouldBe([expected, "Milk"]);
        searched.Items.ShouldHaveSingleItem().Name.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a")]
    public async Task A_localised_page_s_cursor_seeks_on_the_product_s_own_name(string? q)
    {
        // "Zucker" sorts after "Milk" as "Cream" does not, so a cursor minted from the name shown would skip it.
        await SeedLocalisedAsync();
        await fixture.ExecuteAsync("UPDATE catalog.ProductLocalisations SET Name = N'Zucker'");
        await fixture.ExecuteAsync("UPDATE catalog.Products SET Name = CONCAT(Name, N' a')");

        ProductListPage first = await QueryAsync(null, 1, q, ProductSort.Name, locale: "de");
        ProductListPage second = await QueryAsync(first.NextCursor, 1, q, ProductSort.Name, locale: "de");

        first.Items.ShouldHaveSingleItem().Name.ShouldBe("Zucker");
        second.Items.ShouldHaveSingleItem().Name.ShouldBe("Milk a");
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task A_search_reads_a_rename_committed_before_it()
    {
        // The index is this replica's own and outlives each test, so a stale word would show here.
        List<Product> seeded = await SeedAsync(("Walnut lamp", Base));
        (await QueryAsync(null, 20, q: "walnut")).Items.ShouldHaveSingleItem();

        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET Name = N'Brass lamp' WHERE Id = {0}",
            seeded[0].Id.Value);

        (await QueryAsync(null, 20, q: "walnut")).Items.ShouldBeEmpty();
        (await QueryAsync(null, 20, q: "brass")).Items.ShouldHaveSingleItem().Name.ShouldBe("Brass lamp");
    }

    [Fact]
    public async Task A_searched_page_reads_past_a_match_the_listing_no_longer_has_and_still_fills()
    {
        // ADR-309: the index still holds a row deleted by hand, so its batch comes back a row short.
        List<Product> seeded = await SeedAsync(
            ("Pendant 1", Base),
            ("Pendant 2", Base.AddMinutes(1)),
            ("Pendant 3", Base.AddMinutes(2)));
        (await QueryAsync(null, 20, q: "pendant")).Items.Count.ShouldBe(3);
        await fixture.ExecuteAsync("DELETE FROM catalog.Products WHERE Id = {0}", seeded[2].Id.Value);

        ProductListPage first = await QueryAsync(null, 1, q: "pendant");

        first.Items.Select(i => i.Name).ShouldBe(["Pendant 2"]);
        first.NextCursor.ShouldNotBeNull("the next batch found the row that says a next page exists");
        ProductListPage second = await QueryAsync(first.NextCursor, 1, q: "pendant");
        second.Items.Select(i => i.Name).ShouldBe(["Pendant 1"]);
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task A_search_with_no_word_in_it_finds_nothing()
    {
        await SeedAsync(("100% wool", Base));

        ProductListPage page = await QueryAsync(null, 20, q: "%");

        page.Items.ShouldBeEmpty();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task A_search_nothing_matches_is_an_empty_page_with_no_cursor()
    {
        await SeedAsync(("Walnut desk lamp", Base));

        ProductListPage page = await QueryAsync(null, 20, q: "sofa");

        page.Items.ShouldBeEmpty();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task The_name_sort_pages_a_filtered_set_in_order_with_nothing_skipped_or_repeated()
    {
        // Ties on the name, and one row the search excludes, so both the tiebreaker and the filter cross a page.
        List<Product> seeded = await SeedAsync(
            ("Lamp C", Base),
            ("Lamp A", Base.AddMinutes(1)),
            ("Lamp B", Base.AddMinutes(2)),
            ("Lamp A", Base.AddMinutes(3)),
            ("Lamp A", Base.AddMinutes(4)),
            ("Chair", Base.AddMinutes(5)));

        List<ProductSummaryDto> seen = await WalkAsync(2, q: "lamp", sort: ProductSort.Name);

        seen.Select(i => i.Name).ShouldBe(["Lamp A", "Lamp A", "Lamp A", "Lamp B", "Lamp C"]);
        seen.Select(i => i.ProductId).ShouldBeUnique();
        seen.Select(i => i.ProductId).ShouldBe(
            [.. seeded.Where(p => p.Name != "Chair").Select(p => p.Id.Value)],
            ignoreOrder: true);
    }

    [Fact]
    public async Task The_newest_sort_pages_a_filtered_set_with_nothing_skipped_or_repeated()
    {
        await SeedAsync(
            ("Lamp 1", Base),
            ("Chair", Base.AddMinutes(1)),
            ("Lamp 2", Base.AddMinutes(2)),
            ("Lamp 3", Base.AddMinutes(3)),
            ("Chair", Base.AddMinutes(4)));

        List<ProductSummaryDto> seen = await WalkAsync(1, q: "lamp");

        seen.Select(i => i.Name).ShouldBe(["Lamp 3", "Lamp 2", "Lamp 1"]);
    }

    [Fact]
    public async Task A_cursor_reused_under_another_query_is_refused_rather_than_misread()
    {
        await SeedAsync(("Lamp A", Base), ("Lamp B", Base.AddMinutes(1)), ("Lamp C", Base.AddMinutes(2)));
        ProductListPage first = await QueryAsync(null, 1, q: "lamp", sort: ProductSort.Name);

        // The pipeline's ValidationBehavior throws before the handler reads anything (§6.3).
        await Should.ThrowAsync<FluentValidation.ValidationException>(
            () => QueryAsync(first.NextCursor, 1, q: "lamp", sort: ProductSort.Newest));
        await Should.ThrowAsync<FluentValidation.ValidationException>(
            () => QueryAsync(first.NextCursor, 1, q: "lam", sort: ProductSort.Name));
    }

    /// <summary>A root, a child under it and a second root, saved through the aggregate (§12.4).</summary>
    private async Task<(Category Root, Category Child, Category Other)> TreeAsync()
    {
        var root = Category.Create("Lighting", null);
        var child = Category.Create("Desk lamps", root);
        var other = Category.Create("Furniture", null);

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.AddRange(root, child, other);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return (root, child, other);
    }

    private async Task CategoriseAsync(Product product, Category category)
    {
        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET CategoryId = {0} WHERE Id = {1}",
            category.Id.Value,
            product.Id.Value);
    }

    [Fact]
    public async Task A_category_lists_its_own_products_and_its_descendants_and_no_others()
    {
        (Category root, Category child, Category other) = await TreeAsync();
        List<Product> seeded = await SeedAsync(
            ("In the root", Base),
            ("In the child", Base.AddMinutes(1)),
            ("Elsewhere", Base.AddMinutes(2)),
            ("Uncategorised", Base.AddMinutes(3)));
        await CategoriseAsync(seeded[0], root);
        await CategoriseAsync(seeded[1], child);
        await CategoriseAsync(seeded[2], other);

        (await QueryAsync(null, 20, category: root.Id.Value)).Items.Select(i => i.Name)
            .ShouldBe(["In the child", "In the root"]);
        (await QueryAsync(null, 20, category: child.Id.Value)).Items.Select(i => i.Name).ShouldBe(["In the child"]);
        (await QueryAsync(null, 20, category: Guid.CreateVersion7())).Items.ShouldBeEmpty(
            "an unknown category lists nothing rather than everything");
        (await QueryAsync(null, 20)).Items.Count.ShouldBe(4, "no category is the whole catalogue");
    }

    [Theory]
    [InlineData(ProductSort.Newest)]
    [InlineData(ProductSort.Name)]
    public async Task A_category_s_pages_walk_its_subtree_with_a_search_and_nothing_skipped_or_repeated(string sort)
    {
        (Category root, Category child, Category _) = await TreeAsync();
        List<Product> seeded = await SeedAsync(
            ("Lamp A", Base),
            ("Lamp A", Base.AddMinutes(1)),
            ("Chair", Base.AddMinutes(2)),
            ("Lamp B", Base.AddMinutes(3)),
            ("Lamp C", Base.AddMinutes(4)),
            ("Lamp D", Base.AddMinutes(5)));
        foreach ((Product product, int index) in seeded.Select((p, i) => (p, i)).Take(5))
            await CategoriseAsync(product, index % 2 == 0 ? root : child);

        List<ProductSummaryDto> seen = await WalkAsync(2, q: "lamp", sort: sort, category: root.Id.Value);

        seen.Select(i => i.ProductId).ShouldBeUnique();
        seen.Select(i => i.ProductId).ShouldBe(
            [.. seeded.Take(5).Where(p => p.Name != "Chair").Select(p => p.Id.Value)],
            ignoreOrder: true);
    }

    [Fact]
    public async Task A_cursor_reused_under_another_category_is_refused_rather_than_misread()
    {
        (Category root, Category child, Category _) = await TreeAsync();
        List<Product> seeded = await SeedAsync(("Lamp A", Base), ("Lamp B", Base.AddMinutes(1)));
        await CategoriseAsync(seeded[0], child);
        await CategoriseAsync(seeded[1], child);
        ProductListPage first = await QueryAsync(null, 1, category: root.Id.Value);

        await Should.ThrowAsync<FluentValidation.ValidationException>(
            () => QueryAsync(first.NextCursor, 1, category: child.Id.Value));
        await Should.ThrowAsync<FluentValidation.ValidationException>(() => QueryAsync(first.NextCursor, 1));
    }

    [Fact]
    public async Task A_row_carries_its_price_per_kilogram_or_litre_and_one_with_no_measure_none()
    {
        // Priced at 10 EUR each by SeedAsync: 250 g a piece is 40 EUR a kilogram (ADR-295).
        List<Product> seeded = await SeedAsync(("Coffee", Base), ("Lamp", Base.AddMinutes(1)));
        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET NetContentAmount = 250, NetContentUnit = 'GRM' WHERE Id = {0}",
            seeded[0].Id.Value);

        ProductListPage page = await QueryAsync(null, 20);

        ProductSummaryDto coffee = page.Items.Single(i => i.Name == "Coffee");
        coffee.Unit.ShouldBe(UnitsOfMeasure.Piece);
        coffee.NetContentAmount.ShouldBe(250m);
        coffee.NetContentUnit.ShouldBe(NetContent.Gram);
        coffee.PricePerKilogramOrLitre.ShouldBe(new PricePerMeasureDto(40m, "EUR", NetContent.Kilogram));
        page.Items.Single(i => i.Name == "Lamp").PricePerKilogramOrLitre.ShouldBeNull();
    }

    [Fact]
    public async Task A_row_carries_the_unit_and_step_a_quantity_is_ordered_in_listed_or_searched()
    {
        Product cheese = Product.Publish(
            "Cheddar",
            null,
            Money.Of(18m, "EUR"),
            Base,
            unit: "KGM",
            quantityStep: 0.25m);
        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.Add(cheese);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        ProductSummaryDto listed = (await QueryAsync(null, 20)).Items.ShouldHaveSingleItem();
        ProductSummaryDto searched = (await QueryAsync(null, 20, q: "cheddar")).Items.ShouldHaveSingleItem();

        foreach (ProductSummaryDto row in new[] { listed, searched })
        {
            row.Unit.ShouldBe("KGM");
            row.QuantityStep.ShouldBe(0.25m);
        }
    }
}
