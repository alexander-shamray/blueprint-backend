using Catalog.Application.Products;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.GetOwnProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetGallery;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.Domain.Products;
using Catalog.TestSupport;
using Common.Application;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-300's gallery end to end, through the real container, database and a stood-in store (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SetGalleryHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    private FakeProductImageStore Store => fixture.Factory.ImageStore;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        Store.Reset();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, Guid? caller = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller);
    }

    private async Task<OwnProductDetailDto> OwnAsync(Guid productId)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await Caller.QueryAsync(scope.ServiceProvider, new GetOwnProductQuery(productId), Seller)).Value;
    }

    private async Task<Guid> PublishedAsync()
    {
        Result<Guid> published = await SendAsync(
            new PublishProductCommand(Guid.CreateVersion7(), "Walnut desk", null, 19.99m, "EUR"));
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return published.Value;
    }

    private string Uploaded(string extension = "jpg")
    {
        string key = ProductImageKeys.UploadKey(Seller, Guid.CreateVersion7(), extension);
        Store.Upload(key);
        return key;
    }

    private static string Attached(string upload) =>
        upload.Replace(ProductImageKeys.UploadPrefix, ProductImageKeys.ProductPrefix, StringComparison.Ordinal);

    private static SetGalleryCommand Gallery(Guid productId, params string[] images) =>
        new(Guid.CreateVersion7(), productId, images);

    [Fact]
    public async Task Each_upload_is_attached_and_the_gallery_commits_in_order_with_a_local_row_alone()
    {
        Guid productId = await PublishedAsync();
        string first = Uploaded("png");
        string second = Uploaded();

        (await SendAsync(Gallery(productId, first, second))).IsSuccess.ShouldBeTrue();

        // Rebuilt from the destination key, never echoed (§10.8), and in the order the seller sent.
        (await OwnAsync(productId)).Gallery.ShouldBe(
            [
                new GalleryImageDto(Attached(first), $"{FakeProductImageStore.PublicBase}/{Attached(first)}"),
                new GalleryImageDto(Attached(second), $"{FakeProductImageStore.PublicBase}/{Attached(second)}")
            ]);
        Store.Copies.ShouldContain((first, Attached(first), "image/png"));

        // No contract carries the gallery (ADR-284), so the one row is the page cache's (§8.4).
        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Local);
        row.MessageType.ShouldBe(typeof(ProductGalleryChangedDomainEvent).FullName);
    }

    [Fact]
    public async Task A_held_key_keeps_its_image_without_a_copy_and_an_omitted_one_is_dropped()
    {
        Guid productId = await PublishedAsync();
        string first = Uploaded();
        string second = Uploaded();
        (await SendAsync(Gallery(productId, first, second))).IsSuccess.ShouldBeTrue();
        Store.Reset();
        string third = Uploaded("webp");

        (await SendAsync(Gallery(productId, third, Attached(first)))).IsSuccess.ShouldBeTrue();

        (await OwnAsync(productId)).Gallery.Select(i => i.Key).ShouldBe([Attached(third), Attached(first)]);
        Store.Copies.ShouldHaveSingleItem().Source.ShouldBe(third, "a held image is not copied again");

        (await SendAsync(Gallery(productId))).IsSuccess.ShouldBeTrue();
        (await OwnAsync(productId)).Gallery.ShouldBeEmpty();
    }

    [Fact]
    public async Task Two_concurrent_sets_each_replace_the_gallery_whole_rather_than_merging()
    {
        Guid productId = await PublishedAsync();
        string first = Uploaded();
        string second = Uploaded();
        AttachGate gate = Store.Hold(first);

        // The first set is held at its copy, inside its transaction, while the second starts and, unlocked, would
        // load the same empty gallery and commit before it.
        Task<Result> earlier = SendAsync(Gallery(productId, first));
        // A set that ended before its copy fails here rather than hanging on a gate it never reaches.
        await Task.WhenAny(gate.Reached.Task, earlier).WaitAsync(TestContext.Current.CancellationToken);
        gate.Reached.Task.IsCompleted.ShouldBeTrue("the first set ended before its copy");
        Task<Result> later = SendAsync(Gallery(productId, second));
        await Task.WhenAny(later, Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        gate.Opened.SetResult();

        (await earlier).IsSuccess.ShouldBeTrue();
        (await later).IsSuccess.ShouldBeTrue();
        // The later set waited for the earlier one, read its gallery and replaced it, so one image is left.
        (await OwnAsync(productId)).Gallery.Select(i => i.Key).ShouldBe([Attached(second)]);
    }

    [Fact]
    public async Task An_upload_beside_the_key_it_was_attached_under_is_refused()
    {
        Guid productId = await PublishedAsync();
        string upload = Uploaded();
        (await SendAsync(Gallery(productId, upload))).IsSuccess.ShouldBeTrue();
        Store.Reset();
        Store.Upload(upload);

        (await SendAsync(Gallery(productId, Uploaded(), upload, Attached(upload)))).Error
            .ShouldBe(ProductErrors.GalleryImageRepeated);
        Store.Copies.ShouldBeEmpty("the repeat is judged before the first copy");

        (await SendAsync(Gallery(productId, upload))).IsSuccess
            .ShouldBeTrue("a retried upload alone names the image it was attached as");
        (await OwnAsync(productId)).Gallery.ShouldHaveSingleItem();
    }

    public static TheoryData<string> KeysThatAreNotThisSellersImage() => new()
    {
        // Another seller's upload, and a published key this product does not hold, even this seller's.
        ProductImageKeys.UploadKey(Guid.CreateVersion7(), Guid.CreateVersion7(), "jpg"),
        ProductImageKeys.ProductKey(Seller, Guid.CreateVersion7(), "jpg"),
        "https://evil.example/desk.jpg"
    };

    [Theory]
    [MemberData(nameof(KeysThatAreNotThisSellersImage))]
    public async Task A_key_that_is_neither_held_nor_this_sellers_upload_is_refused_and_copies_nothing(string key)
    {
        Guid productId = await PublishedAsync();
        Store.Upload(key);

        // The refused key is last, so the check before any copy is what keeps the first upload unattached.
        (await SendAsync(Gallery(productId, Uploaded(), key))).Error.ShouldBe(ProductErrors.ImageKeyInvalid);

        Store.Copies.ShouldBeEmpty();
        (await OwnAsync(productId)).Gallery.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_upload_that_is_missing_or_not_an_image_is_refused()
    {
        Guid productId = await PublishedAsync();
        string forged = ProductImageKeys.UploadKey(Seller, Guid.CreateVersion7(), "png");
        Store.Upload(forged, ImageAttachOutcome.NotAnImage);

        (await SendAsync(Gallery(productId, ProductImageKeys.UploadKey(Seller, Guid.CreateVersion7(), "jpg"))))
            .Error.ShouldBe(ProductErrors.ImageNotUploaded);
        (await SendAsync(Gallery(productId, forged))).Error.ShouldBe(ProductErrors.ImageNotAnImage);
        (await OwnAsync(productId)).Gallery.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_drafts_and_a_bound_products_gallery_are_set_and_the_draft_stages_nothing()
    {
        Guid draft = (await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Oak desk"))).Value;
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");
        (await SendAsync(Gallery(draft, Uploaded()))).IsSuccess.ShouldBeTrue();
        (await fixture.OutboxAsync()).ShouldBeEmpty("no public read shows a draft (ADR-292)");

        Guid bound = await PublishedAsync();
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), bound, "000-1742", null, [])))
            .IsSuccess.ShouldBeTrue();
        (await SendAsync(Gallery(bound, Uploaded()))).IsSuccess.ShouldBeTrue("the platform's own member (ADR-300)");
    }

    [Fact]
    public async Task Another_sellers_product_is_not_found_and_a_withdrawn_one_is_refused()
    {
        Guid productId = await PublishedAsync();

        (await SendAsync(Gallery(productId), Guid.CreateVersion7())).Error.ShouldBe(ProductErrors.NotFound);

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Gallery(productId))).Error.ShouldBe(ProductErrors.Withdrawn);
    }
}
