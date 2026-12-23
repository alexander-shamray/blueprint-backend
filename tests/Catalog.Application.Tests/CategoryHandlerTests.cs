using Catalog.Application.Categories;
using Catalog.Application.Categories.CreateCategory;
using Catalog.Application.Categories.GetCategories;
using Catalog.Application.Categories.LocaliseCategory;
using Catalog.Application.Products;
using Catalog.Application.Products.CategoriseProduct;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.Domain.Categories;
using Catalog.Domain.Products;
using Catalog.TestSupport;
using Common.Application;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-298's tree and a product's place in it, through the real container and database (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class CategoryHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, Guid? caller = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller);
    }

    private async Task<Guid> CreateAsync(string name, Guid? parent = null)
    {
        Result<Guid> created = await SendAsync(new CreateCategoryCommand(Guid.CreateVersion7(), name, parent));
        created.IsSuccess.ShouldBeTrue(created.IsFailure ? created.Error.Code : null);

        return created.Value;
    }

    private async Task<IReadOnlyList<CategoryDto>> TreeAsync(string? locale = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .QueryAsync(new GetCategoriesQuery(locale), TestContext.Current.CancellationToken);
    }

    private async Task<Guid> PublishedAsync()
    {
        Result<Guid> published = await SendAsync(
            new PublishProductCommand(Guid.CreateVersion7(), "Walnut desk lamp", null, 49.90m, "EUR"));
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return published.Value;
    }

    private static CategoriseProductCommand Categorise(Guid productId, Guid? categoryId) =>
        new(Guid.CreateVersion7(), productId, categoryId);

    [Fact]
    public async Task The_tree_reads_whole_by_name_with_each_node_s_parent()
    {
        Guid lighting = await CreateAsync("Lighting");
        Guid lamps = await CreateAsync("Desk lamps", lighting);
        Guid furniture = await CreateAsync("Furniture");

        (await TreeAsync()).ShouldBe(
            [
                new CategoryDto(lamps, "Desk lamps", lighting),
                new CategoryDto(furniture, "Furniture", null),
                new CategoryDto(lighting, "Lighting", null)
            ]);
        (await fixture.OutboxAsync()).ShouldBeEmpty("nothing outside Catalog reads the tree");
    }

    private Task<Result> LocaliseAsync(Guid category, params CategoryLocalisationInput[] localisations) =>
        SendAsync(new LocaliseCategoryCommand(Guid.CreateVersion7(), category, localisations));

    [Fact]
    public async Task The_tree_is_named_and_ordered_in_the_locale_else_its_language_else_as_each_node_is()
    {
        Guid lighting = await CreateAsync("Lighting");
        Guid lamps = await CreateAsync("Desk lamps", lighting);
        (await LocaliseAsync(lighting, new("de", "Beleuchtung"), new("de-AT", "Licht"))).IsSuccess.ShouldBeTrue();

        CategoryDto own = new(lamps, "Desk lamps", lighting);
        (await TreeAsync("de-AT")).ShouldBe([own, new CategoryDto(lighting, "Licht", null)]);
        (await TreeAsync("de-CH")).ShouldBe([new CategoryDto(lighting, "Beleuchtung", null), own]);
        foreach (string? locale in new[] { "fr", "", null })
            (await TreeAsync(locale)).ShouldBe([own, new CategoryDto(lighting, "Lighting", null)]);
        (await fixture.OutboxAsync()).ShouldBeEmpty("nothing outside Catalog reads the tree");
    }

    [Fact]
    public async Task Localisations_are_replaced_whole_and_an_unknown_category_is_not_found()
    {
        Guid lighting = await CreateAsync("Lighting");
        (await LocaliseAsync(lighting, new("de", "Licht"), new("fr", "Luminaires"))).IsSuccess.ShouldBeTrue();

        (await LocaliseAsync(lighting, new("de", "Beleuchtung"), new("pl", "Lampy"))).IsSuccess.ShouldBeTrue();

        (await TreeAsync("de")).ShouldHaveSingleItem().Name.ShouldBe("Beleuchtung");
        (await TreeAsync("fr")).ShouldHaveSingleItem().Name.ShouldBe("Lighting");
        (await TreeAsync("pl")).ShouldHaveSingleItem().Name.ShouldBe("Lampy");
        (await LocaliseAsync(lighting)).IsSuccess.ShouldBeTrue();
        (await TreeAsync("de")).ShouldHaveSingleItem().Name.ShouldBe("Lighting");
        (await LocaliseAsync(Guid.CreateVersion7(), new CategoryLocalisationInput("de", "Licht")))
            .Error.ShouldBe(CategoryErrors.NotFound);
    }

    [Fact]
    public async Task A_name_is_taken_among_siblings_and_among_roots_whatever_its_case_but_not_across_parents()
    {
        Guid lighting = await CreateAsync("Lighting");
        Guid furniture = await CreateAsync("Furniture");
        await CreateAsync("Lamps", lighting);

        (await SendAsync(new CreateCategoryCommand(Guid.CreateVersion7(), "lamps", lighting)))
            .Error.ShouldBe(CategoryErrors.NameTaken);
        (await SendAsync(new CreateCategoryCommand(Guid.CreateVersion7(), "LIGHTING", null)))
            .Error.ShouldBe(CategoryErrors.NameTaken);
        await CreateAsync("Lamps", furniture);
    }

    [Fact]
    public async Task An_unknown_parent_and_a_level_past_the_deepest_are_refused()
    {
        (await SendAsync(new CreateCategoryCommand(Guid.CreateVersion7(), "Orphan", Guid.CreateVersion7())))
            .Error.ShouldBe(CategoryErrors.ParentNotFound);

        Guid? parent = null;
        for (int level = 1; level <= Category.MaxLevels; level++)
            parent = await CreateAsync($"Level {level}", parent);

        (await SendAsync(new CreateCategoryCommand(Guid.CreateVersion7(), "Too deep", parent)))
            .Error.ShouldBe(CategoryErrors.TooDeep);
    }

    [Fact]
    public async Task A_full_tree_takes_no_more()
    {
        await fixture.ExecuteAsync(
            $"""
            INSERT INTO catalog.Categories (Id, Name, ParentId, Depth)
            SELECT NEWID(), CONCAT(N'Category ', n), NULL, 0
            FROM (SELECT TOP ({Category.MaxCategories}) n = ROW_NUMBER() OVER (ORDER BY (SELECT NULL))
                FROM sys.all_objects a CROSS JOIN sys.all_objects b) s;
            """);

        (await SendAsync(new CreateCategoryCommand(Guid.CreateVersion7(), "One more", null)))
            .Error.ShouldBe(CategoryErrors.TreeFull);
    }

    [Fact]
    public async Task A_published_product_s_category_commits_with_a_local_row_and_nothing_for_the_broker()
    {
        Guid lamps = await CreateAsync("Desk lamps");
        Guid productId = await PublishedAsync();

        (await SendAsync(Categorise(productId, lamps))).IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<Guid>("SELECT Value = CategoryId FROM catalog.Products WHERE Id = {0}", productId))
            .ShouldBe(lamps);

        // No contract carries the category (ADR-284), so the one row is the page cache's (§8.4).
        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Local);
        row.MessageType.ShouldBe(typeof(ProductCategorisedDomainEvent).FullName);
    }

    [Fact]
    public async Task A_null_category_takes_the_product_out_and_a_draft_stages_nothing()
    {
        Guid lamps = await CreateAsync("Desk lamps");
        Guid productId = await PublishedAsync();
        (await SendAsync(Categorise(productId, lamps))).IsSuccess.ShouldBeTrue();

        (await SendAsync(Categorise(productId, null))).IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM catalog.Products WHERE Id = {0} AND CategoryId IS NULL",
                productId))
            .ShouldBe(1);

        Guid draft = (await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Oak desk"))).Value;
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");
        (await SendAsync(Categorise(draft, lamps))).IsSuccess.ShouldBeTrue();
        (await fixture.OutboxAsync()).ShouldBeEmpty("no public read shows a draft (ADR-292)");
    }

    [Fact]
    public async Task A_bound_product_is_categorised_by_hand_and_an_unknown_category_is_refused()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, "000-1742", null, [])))
            .IsSuccess.ShouldBeTrue();

        (await SendAsync(Categorise(productId, await CreateAsync("Desk lamps"))))
            .IsSuccess.ShouldBeTrue("the platform's own member (ADR-298)");
        (await SendAsync(Categorise(productId, Guid.CreateVersion7()))).Error.ShouldBe(ProductErrors.CategoryNotFound);
    }

    [Fact]
    public async Task Another_seller_s_product_is_not_found_and_a_withdrawn_one_is_refused()
    {
        Guid lamps = await CreateAsync("Desk lamps");
        Guid productId = await PublishedAsync();

        (await SendAsync(Categorise(productId, lamps), Guid.CreateVersion7())).Error.ShouldBe(ProductErrors.NotFound);

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Categorise(productId, lamps))).Error.ShouldBe(ProductErrors.Withdrawn);
    }
}
