using System.Text.Json;
using Catalog.Application.Products;
using Catalog.Application.Products.ChangePrice;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishDraft;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetSuspension;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.Domain.Products;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.Infrastructure.Outbox;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>
/// §12.1's application level for ADR-292's draft and ADR-291's two suspensions, through the real container and
/// database: what each write commits, and the Broker rows it stages or does not.
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class DraftAndSuspensionHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    /// <summary>A platform operator, who sells nothing, so no product here is theirs (ADR-301).</summary>
    private static readonly Guid Operator = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(
        ICommand<TResult> command,
        Guid? caller = null,
        string? permission = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller, permission);
    }

    private async Task<Guid> DraftedAsync(decimal? amount = null, string? currency = null)
    {
        Result<Guid> drafted =
            await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Walnut desk", amount, currency));

        return drafted.Value;
    }

    private async Task<Guid> PublishedAsync()
    {
        Result<Guid> published =
            await SendAsync(new PublishProductCommand(Guid.CreateVersion7(), "Walnut desk", null, 19.99m, "EUR"));
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return published.Value;
    }

    private async Task<string[]> BrokerTypesAsync() =>
    [
        .. (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .OrderBy(r => r.OccurredAt)
            .Select(r => r.MessageType)
    ];

    /// <summary>The source's side as the seller, the operator's as the operator holding their claim.</summary>
    private Task<Result> SuspendAsync(Guid productId, SuspensionSide side, bool suspended) =>
        side == SuspensionSide.Operator
            ? SendAsync(
                new SetSuspensionCommand(Guid.CreateVersion7(), productId, side, suspended),
                Operator,
                SetSuspensionHandler.OperatorPermission)
            : SendAsync(new SetSuspensionCommand(Guid.CreateVersion7(), productId, side, suspended));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_barcode_written_while_a_draft_is_published_or_withdrawn_is_in_what_it_loads(bool publish)
    {
        Guid productId = await DraftedAsync(19.99m, "EUR");
        CancellationToken ct = TestContext.Current.CancellationToken;

        // The writer holds what an identify holds, and has not yet written its barcode.
        await using SqlConnection writer = new(fixture.ConnectionString);
        await writer.OpenAsync(ct);
        await using SqlTransaction held = (SqlTransaction)await writer.BeginTransactionAsync(ct);
        await using SqlCommand hold = new(
            """
            SELECT CAST(@@SPID AS int)
            FROM catalog.Products WITH (UPDLOCK, HOLDLOCK)
            WHERE Id = @product;
            """,
            writer,
            held);
        hold.Parameters.AddWithValue("@product", productId);
        int session = (int)(await hold.ExecuteScalarAsync(ct))!;

        Task<Result> ending = publish
            ? SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), productId))
            : SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId));
        while (!ending.IsCompleted &&
            await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = {0}",
                session) == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }

        await using SqlCommand write = new(
            "INSERT INTO catalog.ProductBarcodes (ProductId, Barcode, SellerId) VALUES (@product, N'123', @seller);",
            writer,
            held);
        write.Parameters.AddWithValue("@product", productId);
        write.Parameters.AddWithValue("@seller", Seller);
        await write.ExecuteNonQueryAsync(ct);
        await held.CommitAsync(ct);

        (await ending).IsSuccess.ShouldBeTrue();
        if (publish)
        {
            OutboxMessage row = (await fixture.OutboxAsync()).Single(r => r.Lane == OutboxLane.Broker);
            JsonSerializer.Deserialize<ProductPublished>(row.Payload, fixture.OutboxJson.Options)!
                .Barcodes.ShouldBe(["123"]);
        }
        else
        {
            (await fixture.ScalarAsync<int>(
                    "SELECT Value = COUNT(*) FROM catalog.ProductBarcodes WHERE SellerId IS NOT NULL"))
                .ShouldBe(0, "a withdrawn product releases every barcode it holds (ADR-283)");
        }
    }

    [Fact]
    public async Task A_draft_is_the_callers_with_no_price_and_its_writes_stage_nothing()
    {
        Guid productId = await DraftedAsync();

        (await SendAsync(new ChangePriceCommand(Guid.CreateVersion7(), productId, 19.99m, "EUR"))).IsSuccess
            .ShouldBeTrue();
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, null, "LAMP", ["123"])))
            .IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<string>("SELECT Value = Status FROM catalog.Products WHERE Id = {0}", productId))
            .ShouldBe("Draft");
        (await fixture.ScalarAsync<Guid>("SELECT Value = SellerId FROM catalog.Products WHERE Id = {0}", productId))
            .ShouldBe(Seller);
        (await BrokerTypesAsync()).ShouldBeEmpty("a draft raises no integration event (ADR-292)");
    }

    [Fact]
    public async Task Publishing_a_draft_stages_its_ProductPublished_at_the_publication()
    {
        Guid productId = await DraftedAsync(19.99m, "EUR");

        Result result = await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), productId));

        result.IsSuccess.ShouldBeTrue();
        OutboxMessage row = (await fixture.OutboxAsync()).Single(r => r.Lane == OutboxLane.Broker);
        row.MessageType.ShouldBe(typeof(ProductPublished).FullName);
        ProductPublished published =
            JsonSerializer.Deserialize<ProductPublished>(row.Payload, fixture.OutboxJson.Options)!;
        published.ProductId.ShouldBe(productId);
        published.Amount.ShouldBe(19.99m);
        published.OccurredAt.ShouldBe(
            await fixture.ScalarAsync<DateTimeOffset>(
                "SELECT Value = PublishedAt FROM catalog.Products WHERE Id = {0}",
                productId));
    }

    [Fact]
    public async Task A_draft_with_no_price_and_a_published_product_are_refused_publication()
    {
        Guid draft = await DraftedAsync();
        Guid published = await PublishedAsync();

        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), draft))).Error
            .ShouldBe(ProductErrors.PriceMissing);
        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), published))).Error
            .ShouldBe(ProductErrors.AlreadyPublished);
        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), draft), caller: Guid.CreateVersion7()))
            .Error.ShouldBe(ProductErrors.NotFound);
        (await BrokerTypesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_seller_at_their_bound_publishes_neither_way_until_one_is_withdrawn()
    {
        Guid draft = await DraftedAsync(19.99m, "EUR");
        Guid listed = await PublishedAsync();
        await fixture.ExecuteAsync(
            """
            INSERT INTO catalog.Products (Id, Name, PriceAmount, PriceCurrency, PublishedAt, SellerId)
            SELECT TOP ({0}) NEWID(), N'Lamp', 10.00, 'EUR', SYSDATETIMEOFFSET(), {1}
            FROM sys.all_objects a
            CROSS JOIN sys.all_objects b
            """,
            Product.MaxListedPerSeller - 1,
            Seller);
        PublishProductCommand another = new(Guid.CreateVersion7(), "Walnut desk", null, 19.99m, "EUR");

        (await SendAsync(another)).Error.ShouldBe(ProductErrors.ListingFull);
        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), draft))).Error
            .ShouldBe(ProductErrors.ListingFull);
        (await BrokerTypesAsync()).ShouldBeEmpty();
        (await SendAsync(another with { CommandId = Guid.CreateVersion7() }, caller: Guid.CreateVersion7())).IsSuccess
            .ShouldBeTrue("the bound is each seller's own");

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), listed))).IsSuccess.ShouldBeTrue();
        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), draft))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task A_seller_at_their_bound_of_drafts_adds_none_until_one_is_withdrawn_or_published()
    {
        Guid withdrawn = await DraftedAsync();
        Guid published = await DraftedAsync(19.99m, "EUR");
        await PublishedAsync();
        await fixture.ExecuteAsync(
            """
            INSERT INTO catalog.Products (Id, Name, PublishedAt, SellerId, Status)
            SELECT TOP ({0}) NEWID(), N'Lamp', SYSDATETIMEOFFSET(), {1}, 'Draft'
            FROM sys.all_objects a
            CROSS JOIN sys.all_objects b
            """,
            Product.MaxDraftsPerSeller - 2,
            Seller);

        (await SendAsync(Another())).Error.ShouldBe(ProductErrors.DraftsFull);
        (await SendAsync(Another(), caller: Guid.CreateVersion7())).IsSuccess
            .ShouldBeTrue("the bound is each seller's own");

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), withdrawn))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Another())).IsSuccess.ShouldBeTrue();
        (await SendAsync(Another())).Error.ShouldBe(ProductErrors.DraftsFull);

        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), published))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Another())).IsSuccess.ShouldBeTrue();

        static DraftProductCommand Another() => new(Guid.CreateVersion7(), "Walnut desk", null, null);
    }

    [Fact]
    public async Task A_withdrawn_draft_stages_nothing()
    {
        Guid productId = await DraftedAsync();

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();

        (await BrokerTypesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_published_products_price_cannot_be_unset_by_the_database()
    {
        Guid productId = await PublishedAsync();

        // The check is the schema's half of ADR-293's rule, which the aggregate's guard is the other.
        await Should.ThrowAsync<Exception>(
            () => fixture.ExecuteAsync(
                "UPDATE catalog.Products SET PriceAmount = NULL, PriceCurrency = NULL WHERE Id = {0}",
                productId));
    }

    [Fact]
    public async Task Each_side_lifts_only_its_own_flag_and_each_change_of_the_answer_stages_once()
    {
        Guid productId = await PublishedAsync();

        (await SuspendAsync(productId, SuspensionSide.Source, true)).IsSuccess.ShouldBeTrue();
        (await SuspendAsync(productId, SuspensionSide.Operator, true)).IsSuccess.ShouldBeTrue();
        (await SuspendAsync(productId, SuspensionSide.Source, false)).IsSuccess.ShouldBeTrue();

        (await BrokerTypesAsync()).ShouldBe([typeof(ProductSuspended).FullName!]);

        (await SuspendAsync(productId, SuspensionSide.Operator, false)).IsSuccess.ShouldBeTrue();

        (await BrokerTypesAsync()).ShouldBe([typeof(ProductSuspended).FullName!, typeof(ProductResumed).FullName!]);
        (await fixture.ScalarAsync<DateTimeOffset>(
                "SELECT Value = SuspensionChangedAt FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe((await fixture.OutboxAsync()).Max(r => r.OccurredAt));
    }

    [Fact]
    public async Task A_bound_products_source_flag_is_its_sources_and_its_operator_flag_the_operators()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, "000-1742", null, [])))
            .IsSuccess.ShouldBeTrue();

        (await SuspendAsync(productId, SuspensionSide.Source, true)).Error.ShouldBe(ProductErrors.OwnedBySource);
        (await SuspendAsync(productId, SuspensionSide.Operator, true)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task A_product_its_seller_suspended_on_the_source_side_is_not_bound_until_lifted()
    {
        Guid productId = await PublishedAsync();
        (await SuspendAsync(productId, SuspensionSide.Source, true)).IsSuccess.ShouldBeTrue();

        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, "000-1742", null, [])))
            .Error.ShouldBe(ProductErrors.SourceSuspended, "once bound, no route of the seller's could lift it");
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), productId, null, "LAMP", [])))
            .IsSuccess.ShouldBeTrue("an unbound write keeps the flag the seller's");
    }

    [Fact]
    public async Task A_draft_and_another_sellers_product_cannot_be_suspended_by_the_source()
    {
        Guid draft = await DraftedAsync();
        Guid published = await PublishedAsync();

        (await SuspendAsync(draft, SuspensionSide.Operator, true)).Error.ShouldBe(ProductErrors.Draft);
        (await SendAsync(
                new SetSuspensionCommand(Guid.CreateVersion7(), published, SuspensionSide.Source, true),
                caller: Guid.CreateVersion7()))
            .Error.ShouldBe(ProductErrors.NotFound);
        (await BrokerTypesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_operators_flag_is_asked_of_the_claim_and_never_of_the_owner()
    {
        Guid published = await PublishedAsync();
        Guid withdrawn = await PublishedAsync();
        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), withdrawn))).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        // The seller without the claim, as a caller past a route whose policy was dropped would be (§11.4).
        (await SendAsync(new SetSuspensionCommand(Guid.CreateVersion7(), published, SuspensionSide.Operator, true)))
            .Error.ShouldBe(ProductErrors.NotFound);
        (await BrokerTypesAsync()).ShouldBeEmpty();

        (await SuspendAsync(Guid.CreateVersion7(), SuspensionSide.Operator, true))
            .Error.ShouldBe(ProductErrors.NotFound);
        (await SuspendAsync(withdrawn, SuspensionSide.Operator, true)).Error.ShouldBe(ProductErrors.Withdrawn);
        (await SuspendAsync(published, SuspensionSide.Operator, true)).IsSuccess.ShouldBeTrue();

        (await BrokerTypesAsync()).ShouldBe([typeof(ProductSuspended).FullName!]);
    }
}
