using Catalog.Application.Products;
using Catalog.Application.Products.ChangePrice;
using Catalog.Application.Products.GetBoundProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.ImportPrices;
using Catalog.Application.Products.ImportProducts;
using Catalog.Application.Products.Imports;
using Catalog.Application.Products.PublishDraft;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetShelfLifeMargin;
using Catalog.Application.Products.SetText;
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

/// <summary>ADR-362's two imports end to end, through the real container and database (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ImportHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    /// <summary>The importing service, which sells nothing.</summary>
    private static readonly Guid Importer = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, Guid? caller = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller);
    }

    private async Task<IReadOnlyList<ImportAnswer>> ImportAsync(params ProductRecord[] records)
    {
        Result<ImportResult> result = await SendAsync(new ImportProductsCommand(Seller, records), Importer);

        return result.Value.Records;
    }

    private async Task<IReadOnlyList<ImportAnswer>> PriceAsync(params PriceRecord[] records)
    {
        Result<ImportResult> result = await SendAsync(new ImportPricesCommand(Seller, records), Importer);

        return result.Value.Records;
    }

    private static ProductRecord Lamp(string externalId = "000-1742", params string[] barcodes) =>
        new(externalId, "LAMP DESK WALNUT 40W", "C62", barcodes, true, false);

    private static ProductRecord Deletion(string externalId = "000-1742") =>
        new(externalId, null, null, null, null, true);

    private async Task<Guid> ImportedAsync(ProductRecord? record = null)
    {
        ImportAnswer answer = (await ImportAsync(record ?? Lamp())).ShouldHaveSingleItem();
        answer.Outcome.ShouldBe(nameof(ImportOutcome.Created));

        return answer.ProductId.ShouldNotBeNull();
    }

    /// <summary>Imported, priced and published, with its rows cleared so each test sees its own.</summary>
    private async Task<Guid> OnSaleAsync(ProductRecord? record = null)
    {
        Guid id = await ImportedAsync(record);
        (await PriceAsync(new PriceRecord((record ?? Lamp()).ExternalId, 49.90m, "EUR")))
            .ShouldHaveSingleItem().Outcome.ShouldBe(nameof(ImportOutcome.Updated));
        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), id))).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return id;
    }

    private async Task<string[]> BrokerTypesAsync() =>
    [
        .. (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .OrderBy(r => r.OccurredAt)
            .Select(r => r.MessageType)
    ];

    private Task<T> ColumnAsync<T>(string column, Guid productId) =>
        fixture.ScalarAsync<T>($"SELECT Value = {column} FROM catalog.Products WHERE Id = {{0}}", productId);

    [Fact]
    public async Task A_new_product_is_a_draft_of_the_named_sellers_that_nobody_is_told_of()
    {
        Guid id = await ImportedAsync(Lamp(barcodes: "4006381333931") with { Unit = "KGM" });

        (await ColumnAsync<string>("Status", id)).ShouldBe("Draft");
        (await ColumnAsync<Guid>("SellerId", id)).ShouldBe(Seller);
        (await ColumnAsync<string>("Name", id)).ShouldBe("LAMP DESK WALNUT 40W");
        (await ColumnAsync<string>("AccountingName", id)).ShouldBe("LAMP DESK WALNUT 40W");
        (await ColumnAsync<string>("Unit", id)).ShouldBe("KGM");
        (await fixture.OutboxAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_import_drafts_nothing_past_the_sellers_bound_and_still_updates_what_they_have()
    {
        Guid known = await ImportedAsync();
        await fixture.ExecuteAsync(
            """
            INSERT INTO catalog.Products (Id, Name, PublishedAt, SellerId, Status)
            SELECT TOP ({0}) NEWID(), N'Lamp', SYSDATETIMEOFFSET(), {1}, 'Draft'
            FROM sys.all_objects a
            CROSS JOIN sys.all_objects b
            """,
            Product.MaxDraftsPerSeller - 2,
            Seller);

        IReadOnlyList<ImportAnswer> answers =
            await ImportAsync(Lamp("000-1743"), Lamp("000-1744"), Lamp() with { AccountingName = "LAMP DESK" });

        answers.Select(a => a.Outcome).ShouldBe(
            [nameof(ImportOutcome.Created), nameof(ImportOutcome.Refused), nameof(ImportOutcome.Updated)]);
        answers[1].Reason.ShouldBe(ProductErrors.DraftsFull.Code);
        answers[2].ProductId.ShouldBe(known);
    }

    [Fact]
    public async Task The_same_page_again_changes_nothing_and_answers_with_the_same_products()
    {
        ProductRecord[] page = [Lamp("1", "a", "b"), Lamp("2") with { ForSale = false }, Deletion("3")];
        IReadOnlyList<ImportAnswer> first = await ImportAsync(page);
        await PriceAsync(new PriceRecord("1", 5m, "EUR"));

        IReadOnlyList<ImportAnswer> second = await ImportAsync(page);

        first.Select(a => a.Outcome).ShouldBe(["Created", "Created", "Unchanged"]);
        first[2].ProductId.ShouldBeNull("a product deleted before it was known is not drafted");
        second.Select(a => a.Outcome).ShouldBe(["Unchanged", "Unchanged", "Unchanged"]);
        second.Select(a => a.ProductId).ShouldBe(first.Select(a => a.ProductId));
        (await PriceAsync(new PriceRecord("1", 5m, "eur"))).ShouldHaveSingleItem().Outcome.ShouldBe("Unchanged");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products")).ShouldBe(2);
    }

    [Fact]
    public async Task A_record_already_held_waits_for_no_writer_of_its_product()
    {
        // What lets a page sent again after its deadline go on from where it stopped: no unit, so no lock.
        Guid id = await OnSaleAsync(Lamp(barcodes: "1"));
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqlConnection writer = new(fixture.ConnectionString);
        await writer.OpenAsync(ct);
        await using SqlTransaction held = (SqlTransaction)await writer.BeginTransactionAsync(ct);
        await using SqlCommand hold =
            new("SELECT Id FROM catalog.Products WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id", writer, held);
        hold.Parameters.AddWithValue("@id", id);
        await hold.ExecuteScalarAsync(ct);

        (await ImportAsync(Lamp(barcodes: "1")).WaitAsync(TimeSpan.FromSeconds(20), ct))
            .ShouldHaveSingleItem().Outcome.ShouldBe("Unchanged");
        (await PriceAsync(new PriceRecord("000-1742", 49.90m, "EUR")).WaitAsync(TimeSpan.FromSeconds(20), ct))
            .ShouldHaveSingleItem().Outcome.ShouldBe("Unchanged");
    }

    [Fact]
    public async Task An_import_sets_the_sources_members_and_leaves_the_sellers()
    {
        Guid id = await OnSaleAsync(Lamp(barcodes: "1"));
        (await SendAsync(new SetTextCommand(Guid.CreateVersion7(), id, "Walnut desk lamp", null, [])))
            .IsSuccess.ShouldBeTrue();
        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), id, 5))).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        ImportAnswer answer = (await ImportAsync(Lamp(barcodes: ["1", "2"]) with { AccountingName = "LAMP 60W" }))
            .ShouldHaveSingleItem();

        answer.ShouldBe(new ImportAnswer("000-1742", "Updated", id, 5, null, null));
        (await ColumnAsync<string>("Name", id)).ShouldBe("Walnut desk lamp");
        (await ColumnAsync<string>("AccountingName", id)).ShouldBe("LAMP 60W");
        (await BrokerTypesAsync()).ShouldBe([typeof(ProductIdentifiersChanged).FullName!]);
    }

    [Fact]
    public async Task A_refused_record_leaves_the_rest_of_its_page_applied()
    {
        await ImportedAsync(Lamp("held", "taken"));

        IReadOnlyList<ImportAnswer> answers = await ImportAsync(
            Lamp("first"),
            Lamp("collides", "taken"),
            Lamp("unlisted") with { Unit = "XXX" },
            Lamp("nameless") with { AccountingName = " " },
            Lamp("blank-code", ""),
            Lamp(" padded"),
            Lamp("first") with { AccountingName = "ANOTHER" },
            Lamp("last"));

        answers.Select(a => a.Reason ?? a.Outcome).ShouldBe(
            [
                "Created",
                "product.barcode_taken",
                "product.unit_unlisted",
                "product.accounting_name_invalid",
                "product.barcodes_invalid",
                "product.external_id_invalid",
                "product.external_id_repeated",
                "Created"
            ]);
        answers[1].Outcome.ShouldBe("Refused");
        answers[1].Message.ShouldNotBeNull().ShouldContain("'taken'");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM catalog.Products")).ShouldBe(3);
    }

    [Fact]
    public async Task A_published_products_unit_is_refused_and_a_drafts_follows_its_source()
    {
        Guid draft = await ImportedAsync(Lamp("draft"));
        Guid published = await OnSaleAsync(Lamp("published"));

        IReadOnlyList<ImportAnswer> answers = await ImportAsync(
            Lamp("draft") with { Unit = "KGM" },
            Lamp("published") with { Unit = "KGM" });

        answers.Select(a => a.Reason ?? a.Outcome).ShouldBe(["Updated", "product.unit_fixed"]);
        (await ColumnAsync<string>("Unit", draft)).ShouldBe("KGM");
        (await ColumnAsync<string>("Unit", published)).ShouldBe("C62");
    }

    [Fact]
    public async Task A_product_not_for_sale_or_deleted_is_suspended_and_one_for_sale_again_resumes()
    {
        await OnSaleAsync();

        await ImportAsync(Lamp() with { ForSale = false });
        (await ImportAsync(Deletion())).ShouldHaveSingleItem().Outcome.ShouldBe("Unchanged");
        await ImportAsync(Lamp());
        await ImportAsync(Deletion());

        (await BrokerTypesAsync()).ShouldBe(
            [
                typeof(ProductSuspended).FullName!,
                typeof(ProductResumed).FullName!,
                typeof(ProductSuspended).FullName!
            ]);
    }

    [Fact]
    public async Task A_draft_its_source_suspended_is_announced_as_suspended_once_published()
    {
        Guid id = await ImportedAsync(Lamp() with { ForSale = false });
        await PriceAsync(new PriceRecord("000-1742", 49.90m, "EUR"));
        (await fixture.OutboxAsync()).ShouldBeEmpty();

        (await SendAsync(new PublishDraftCommand(Guid.CreateVersion7(), id))).IsSuccess.ShouldBeTrue();

        (await BrokerTypesAsync()).ShouldBe(
            [typeof(ProductPublished).FullName!, typeof(ProductSuspended).FullName!]);
    }

    [Fact]
    public async Task A_withdrawn_product_takes_no_import_and_its_deletion_is_no_news()
    {
        Guid id = await OnSaleAsync();
        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), id))).IsSuccess.ShouldBeTrue();

        (await ImportAsync(Lamp())).ShouldHaveSingleItem().Reason.ShouldBe("product.withdrawn");
        (await PriceAsync(new PriceRecord("000-1742", 1m, "EUR")))
            .ShouldHaveSingleItem().Reason.ShouldBe("product.withdrawn");
        (await ImportAsync(Deletion())).ShouldHaveSingleItem().Outcome.ShouldBe("Unchanged");
    }

    [Fact]
    public async Task A_bound_products_price_is_its_sources_and_not_a_persons()
    {
        Guid id = await OnSaleAsync();

        (await SendAsync(new ChangePriceCommand(Guid.CreateVersion7(), id, 1m, "EUR")))
            .Error.ShouldBe(ProductErrors.OwnedBySource);
        (await PriceAsync(new PriceRecord("000-1742", 54.90m, "EUR")))
            .ShouldHaveSingleItem().ShouldBe(new ImportAnswer("000-1742", "Updated", id, 0, null, null));

        (await ColumnAsync<decimal>("PriceAmount", id)).ShouldBe(54.90m);
        (await BrokerTypesAsync()).ShouldBe([typeof(PriceChanged).FullName!]);
    }

    [Fact]
    public async Task A_price_that_cannot_stand_is_refused_alone()
    {
        Guid id = await OnSaleAsync();
        await ImportedAsync(Lamp("draft"));

        IReadOnlyList<ImportAnswer> answers = await PriceAsync(
            new PriceRecord("unknown", 1m, "EUR"),
            new PriceRecord("000-1742", 1m, "USD"),
            new PriceRecord("draft", 1m, "USD"),
            new PriceRecord("draft", 2m, "EUR"),
            new PriceRecord("negative", -1m, "EUR"),
            new PriceRecord("vast", 1_000_000_000_000_000m, "EUR"),
            new PriceRecord("odd", 1m, "E1R"),
            new PriceRecord("", 1m, "EUR"));

        answers.Select(a => a.Reason ?? a.Outcome).ShouldBe(
            [
                "product.not_found",
                "product.currency_fixed",
                "Updated",
                "product.external_id_repeated",
                "product.amount_invalid",
                "product.amount_invalid",
                "product.currency_invalid",
                "product.external_id_invalid"
            ]);
        (await ColumnAsync<decimal>("PriceAmount", id)).ShouldBe(49.90m);
    }

    [Fact]
    public async Task A_product_a_person_bound_is_found_and_another_sellers_is_not()
    {
        Guid bound = (await SendAsync(
            new PublishProductCommand(Guid.CreateVersion7(), "Walnut desk lamp", null, 10m, "EUR"))).Value;
        (await SendAsync(new IdentifyProductCommand(Guid.CreateVersion7(), bound, "000-1742", null, [])))
            .IsSuccess.ShouldBeTrue();

        (await ImportAsync(Lamp())).ShouldHaveSingleItem().ProductId.ShouldBe(bound);

        Result<ImportResult> elsewhere =
            await SendAsync(new ImportProductsCommand(Guid.CreateVersion7(), [Lamp()]), Importer);
        elsewhere.Value.Records.ShouldHaveSingleItem().Outcome.ShouldBe("Created");
    }

    [Fact]
    public async Task Two_pages_that_bring_one_new_product_at_once_draft_it_once()
    {
        for (int round = 0; round < 10; round++)
        {
            string externalId = $"race-{round}";

            IReadOnlyList<ImportAnswer>[] pages = await Task.WhenAll(
                Task.Run(() => ImportAsync(Lamp(externalId, externalId))),
                Task.Run(() => ImportAsync(Lamp(externalId, externalId))));

            pages.Select(p => p.ShouldHaveSingleItem().Outcome).ShouldBe(["Created", "Unchanged"], ignoreOrder: true);
        }
    }

    [Fact]
    public async Task The_lookup_answers_what_an_import_would_for_a_withdrawn_product_too()
    {
        Guid id = await OnSaleAsync();
        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), id, 5))).IsSuccess.ShouldBeTrue();
        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), id))).IsSuccess.ShouldBeTrue();
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        (await Caller.QueryAsync(scope.ServiceProvider, new GetBoundProductQuery(Seller, "000-1742"), Importer))
            .Value.ShouldBe(new BoundProductDto(id, 5));
        (await Caller.QueryAsync(scope.ServiceProvider, new GetBoundProductQuery(Importer, "000-1742"), Importer))
            .Error.ShouldBe(ProductErrors.NotFound);
    }
}
