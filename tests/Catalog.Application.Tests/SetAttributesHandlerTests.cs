using Catalog.Application.Products;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetAttributes;
using Catalog.Application.Products.SetShelfLifeMargin;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.Domain.Products;
using Catalog.TestSupport;
using Common.Application;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-295's attributes end to end, through the real container and database (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SetAttributesHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, Guid? caller = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller);
    }

    private async Task<Guid> PublishedAsync()
    {
        Result<Guid> published = await SendAsync(
            new PublishProductCommand(Guid.CreateVersion7(), "Walnut desk", null, 19.99m, "EUR"));
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return published.Value;
    }

    private static SetAttributesCommand Attributes(Guid productId) =>
        new(Guid.CreateVersion7(), productId, "Hollow Oak", "Walnut.\nBrass.", 1.8m, NetContent.Kilogram, 365);

    [Fact]
    public async Task The_attributes_commit_with_a_local_row_and_nothing_for_the_broker()
    {
        Guid productId = await PublishedAsync();

        (await SendAsync(Attributes(productId))).IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<string>("SELECT Value = Brand FROM catalog.Products WHERE Id = {0}", productId))
            .ShouldBe("Hollow Oak");
        (await fixture.ScalarAsync<decimal>(
                "SELECT Value = NetContentAmount FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe(1.8m);
        (await fixture.ScalarAsync<string>(
                "SELECT Value = NetContentUnit FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe(NetContent.Kilogram);

        // No contract carries an attribute (ADR-284), so the one row is the page cache's (§8.4).
        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Local);
        row.MessageType.ShouldBe(typeof(ProductAttributesChangedDomainEvent).FullName);
    }

    [Fact]
    public async Task A_null_member_clears_it_and_a_draft_stages_nothing()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(Attributes(productId))).IsSuccess.ShouldBeTrue();

        (await SendAsync(new SetAttributesCommand(Guid.CreateVersion7(), productId, null, null, null, null, null)))
            .IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*) FROM catalog.Products
                WHERE Id = {0} AND Brand IS NULL AND Composition IS NULL AND NetContentAmount IS NULL
                    AND NetContentUnit IS NULL AND ShelfLifeDays IS NULL
                """,
                productId))
            .ShouldBe(1);

        Guid draft = (await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Oak desk"))).Value;
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");
        (await SendAsync(Attributes(draft))).IsSuccess.ShouldBeTrue();
        (await fixture.OutboxAsync()).ShouldBeEmpty("no public read shows a draft (ADR-292)");
    }

    [Fact]
    public async Task A_bound_products_attributes_are_set_by_hand()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, "000-1742", null, [])))
            .IsSuccess.ShouldBeTrue();

        (await SendAsync(Attributes(productId))).IsSuccess.ShouldBeTrue("the platform's own members (ADR-295)");
    }

    [Fact]
    public async Task A_shelf_life_no_longer_than_the_set_margin_is_refused()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), productId, 30))).IsSuccess.ShouldBeTrue();

        (await SendAsync(Attributes(productId) with { ShelfLifeDays = 30 }))
            .Error.ShouldBe(ProductErrors.MarginNotShorterThanShelfLife);

        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM catalog.Products WHERE Id = {0} AND ShelfLifeDays IS NULL",
                productId))
            .ShouldBe(1);
        (await SendAsync(Attributes(productId) with { ShelfLifeDays = 31 })).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task A_margin_not_shorter_than_the_stated_shelf_life_is_refused()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(Attributes(productId) with { ShelfLifeDays = 30 })).IsSuccess.ShouldBeTrue();

        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), productId, 30)))
            .Error.ShouldBe(ProductErrors.MarginNotShorterThanShelfLife);

        (await fixture.ScalarAsync<int>(
                "SELECT Value = MinimumRemainingShelfLifeDays FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe(0);
        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), productId, 29))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Another_sellers_product_is_not_found_and_a_withdrawn_one_is_refused()
    {
        Guid productId = await PublishedAsync();

        (await SendAsync(Attributes(productId), Guid.CreateVersion7())).Error.ShouldBe(ProductErrors.NotFound);

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Attributes(productId))).Error.ShouldBe(ProductErrors.Withdrawn);
    }
}
