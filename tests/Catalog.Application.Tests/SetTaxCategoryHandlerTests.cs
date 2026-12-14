using Catalog.Application.Products;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetTaxCategory;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-340's tax category end to end, through the real container and database (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SetTaxCategoryHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, Guid? caller = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller);
    }

    private async Task<Guid> PublishedAsync(string? taxCategory = null)
    {
        Result<Guid> published = await SendAsync(
            new PublishProductCommand(
                Guid.CreateVersion7(),
                "Walnut desk",
                null,
                19.99m,
                "EUR",
                TaxCategory: taxCategory));

        return published.Value;
    }

    private static SetTaxCategoryCommand Category(Guid productId, string category = "reduced") =>
        new(Guid.CreateVersion7(), productId, category);

    private Task<string?> StoredAsync(Guid productId) =>
        fixture.ScalarAsync<string?>("SELECT Value = TaxCategory FROM catalog.Products WHERE Id = {0}", productId);

    [Fact]
    public async Task A_category_named_at_publication_is_stored_published_and_then_fixed()
    {
        Guid productId = await PublishedAsync("reduced");

        (await StoredAsync(productId)).ShouldBe("reduced");
        (await fixture.OutboxAsync()).ShouldHaveSingleItem().Payload.ShouldContain("\"TaxCategory\":\"reduced\"");

        (await SendAsync(Category(productId))).IsSuccess.ShouldBeTrue("the category it has is no change");
        (await SendAsync(Category(productId, "standard"))).Error.ShouldBe(ProductErrors.TaxCategoryFixed);
        (await StoredAsync(productId)).ShouldBe("reduced");
        (await fixture.OutboxAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task One_named_later_stages_the_publication_again_for_the_subscribers_that_have_none()
    {
        Guid productId = await PublishedAsync();
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");
        await fixture.ExecuteAsync(
            "UPDATE catalog.Products SET PublishedAt = '2020-01-01', LastEventAt = '2020-01-01'");

        (await SendAsync(Category(productId))).IsSuccess.ShouldBeTrue();

        (await StoredAsync(productId)).ShouldBe("reduced");
        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Broker);
        row.MessageType.ShouldBe(typeof(ProductPublished).FullName);
        row.Payload.ShouldContain("\"TaxCategory\":\"reduced\"");
        row.OccurredAt.ShouldBeGreaterThan(
            DateTimeOffset.UtcNow.AddHours(-1),
            "a row as old as the product would page as a stalled lane (§13.6)");
    }

    [Fact]
    public async Task A_drafts_stages_nothing_another_sellers_is_not_found_and_a_withdrawn_one_is_refused()
    {
        Guid draft = (await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Oak desk"))).Value;
        (await SendAsync(Category(draft))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Category(draft, "standard"))).IsSuccess.ShouldBeTrue();
        (await StoredAsync(draft)).ShouldBe("standard");
        (await fixture.OutboxAsync()).ShouldBeEmpty("a draft's publication carries its category (ADR-293)");

        Guid productId = await PublishedAsync();
        (await SendAsync(Category(productId), Guid.CreateVersion7())).Error.ShouldBe(ProductErrors.NotFound);

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Category(productId))).Error.ShouldBe(ProductErrors.Withdrawn);
    }
}
