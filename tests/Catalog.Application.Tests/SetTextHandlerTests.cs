using Catalog.Application.Products;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetText;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.Domain.Products;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-304's text edit end to end, through the real container and database (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SetTextHandlerTests(ServiceFixture fixture) : IAsyncLifetime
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
            new PublishProductCommand(
                Guid.CreateVersion7(),
                "Walnut desk",
                null,
                19.99m,
                "EUR",
                Localisations: [new("de-DE", "Schreibtisch")]));
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return published.Value;
    }

    private static SetTextCommand Text(Guid productId, string name = "Walnut writing desk") =>
        new(Guid.CreateVersion7(), productId, name, "Oiled.", [new("de-DE", "Sekretär"), new("fr-FR", "Bureau")]);

    [Fact]
    public async Task A_rename_commits_with_a_broker_row_carrying_the_names_and_a_local_row_for_the_cache()
    {
        Guid productId = await PublishedAsync();

        (await SendAsync(Text(productId))).IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<string>("SELECT Value = Name FROM catalog.Products WHERE Id = {0}", productId))
            .ShouldBe("Walnut writing desk");
        (await fixture.ScalarAsync<string>(
                "SELECT Value = Name FROM catalog.ProductLocalisations WHERE ProductId = {0} AND Locale = 'de-DE'",
                productId))
            .ShouldBe("Sekretär");
        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM catalog.ProductLocalisations WHERE ProductId = {0}",
                productId))
            .ShouldBe(2);

        IReadOnlyList<OutboxMessage> rows = await fixture.OutboxAsync();
        rows.Count.ShouldBe(2);
        OutboxMessage broker = rows.Single(r => r.Lane == OutboxLane.Broker);
        broker.MessageType.ShouldBe(typeof(ProductRenamed).FullName);
        broker.Payload.ShouldContain("Bureau");
        broker.Payload.ShouldNotContain("Oiled", Case.Sensitive, "a description rides no event (ADR-284)");
        rows.Single(r => r.Lane == OutboxLane.Local)
            .MessageType.ShouldBe(typeof(ProductTextChangedDomainEvent).FullName);
    }

    [Fact]
    public async Task A_description_alone_stages_the_local_row_and_a_draft_stages_nothing()
    {
        Guid productId = await PublishedAsync();

        SetTextCommand described =
            new(Guid.CreateVersion7(), productId, "Walnut desk", "Oiled.", [new("de-DE", "Schreibtisch")]);
        (await SendAsync(described)).IsSuccess.ShouldBeTrue();

        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Local);

        Guid draft = (await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Oak desk"))).Value;
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");
        (await SendAsync(Text(draft))).IsSuccess.ShouldBeTrue();
        (await fixture.OutboxAsync()).ShouldBeEmpty("a draft's publication carries its names (ADR-293)");
    }

    [Fact]
    public async Task A_bound_products_text_is_set_by_hand()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, "000-1742", null, [])))
            .IsSuccess.ShouldBeTrue();

        (await SendAsync(Text(productId))).IsSuccess.ShouldBeTrue("the name stays the seller's (ADR-283)");
    }

    [Fact]
    public async Task Another_sellers_product_is_not_found_and_a_withdrawn_one_is_refused()
    {
        Guid productId = await PublishedAsync();

        (await SendAsync(Text(productId), Guid.CreateVersion7())).Error.ShouldBe(ProductErrors.NotFound);

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Text(productId))).Error.ShouldBe(ProductErrors.Withdrawn);
    }
}
