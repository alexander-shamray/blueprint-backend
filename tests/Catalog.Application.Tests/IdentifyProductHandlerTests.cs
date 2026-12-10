using System.Text.Json;
using Catalog.Application.Products;
using Catalog.Application.Products.ChangePrice;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetShelfLifeMargin;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.Infrastructure.Outbox;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-283's identifiers and binding end to end, through the real container and database (§12.1).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class IdentifyProductHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>The seller every product here is published by, and the default caller.</summary>
    private static readonly Guid Seller = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, Guid? caller = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await Caller.SendAsync(scope.ServiceProvider, command, caller ?? Seller);
    }

    /// <summary>A published product, with its <c>ProductPublished</c> row cleared so each test sees its own.</summary>
    private async Task<Guid> PublishedAsync(Guid? seller = null, params string[] barcodes)
    {
        Result<Guid> published = await SendAsync(
            new PublishProductCommand(Guid.CreateVersion7(), "Walnut desk", null, 19.99m, "EUR", Barcodes: barcodes),
            seller);

        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        return published.Value;
    }

    private static IdentifyProductCommand Identify(Guid productId, string? externalId, params string[] barcodes) =>
        new(Guid.CreateVersion7(), productId, externalId, "DESK WAL", barcodes);

    private Task<int> BarcodesAsync(Guid productId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM catalog.ProductBarcodes WHERE ProductId = {0}",
            productId);

    [Fact]
    public async Task The_identifiers_and_their_event_row_commit_together()
    {
        Guid productId = await PublishedAsync(barcodes: ["1", "2"]);

        (await SendAsync(Identify(productId, "000-1742", "2", "3"))).IsSuccess.ShouldBeTrue();

        (await fixture.ScalarAsync<string>(
                "SELECT Value = ExternalId FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe("000-1742");
        (await fixture.ScalarAsync<string>(
                "SELECT Value = AccountingName FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe("DESK WAL");
        (await BarcodesAsync(productId)).ShouldBe(2);

        // The Broker lane alone: the one-product read carries no identifier, so nothing cached is dropped (§8.4).
        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Broker);
        row.MessageType.ShouldBe(typeof(ProductIdentifiersChanged).FullName);

        ProductIdentifiersChanged changed =
            JsonSerializer.Deserialize<ProductIdentifiersChanged>(row.Payload, fixture.OutboxJson.Options)!;
        changed.MessageId.ShouldBe(row.MessageId, "one identity, not two (§9.1)");
        changed.ProductId.ShouldBe(productId);
        changed.ExternalId.ShouldBe("000-1742");
        changed.Barcodes.ShouldBe(["2", "3"]);
    }

    [Fact]
    public async Task A_bound_products_price_and_identifiers_are_refused_by_hand_and_its_margin_is_not()
    {
        Guid productId = await PublishedAsync();
        (await SendAsync(Identify(productId, "000-1742", "1"))).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteAsync("DELETE FROM catalog.OutboxMessages");

        (await SendAsync(new ChangePriceCommand(Guid.CreateVersion7(), productId, 24.50m, "EUR")))
            .Error.ShouldBe(ProductErrors.OwnedBySource);
        (await SendAsync(Identify(productId, "000-1742", "1", "2"))).Error.ShouldBe(ProductErrors.OwnedBySource);

        (await fixture.OutboxAsync()).ShouldBeEmpty();
        (await fixture.ScalarAsync<decimal>(
                "SELECT Value = PriceAmount FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe(19.99m);
        (await BarcodesAsync(productId)).ShouldBe(1);

        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), productId, 5))).IsSuccess.ShouldBeTrue();
        (await fixture.ScalarAsync<int>(
                "SELECT Value = MinimumRemainingShelfLifeDays FROM catalog.Products WHERE Id = {0}",
                productId))
            .ShouldBe(5);
    }

    [Fact]
    public async Task An_external_identifier_names_one_product_of_a_seller_even_once_that_one_is_withdrawn()
    {
        Guid first = await PublishedAsync();
        Guid second = await PublishedAsync();
        Guid elsewhere = await PublishedAsync(seller: Guid.Parse("0199b0c4-0000-7000-8000-000000000001"));
        (await SendAsync(Identify(first, "000-1742"))).IsSuccess.ShouldBeTrue();

        (await SendAsync(Identify(second, "000-1742"))).Error.ShouldBe(ProductErrors.ExternalIdTaken);
        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), first))).IsSuccess.ShouldBeTrue();
        (await SendAsync(Identify(second, "000-1742"))).Error.ShouldBe(ProductErrors.ExternalIdTaken);

        (await SendAsync(Identify(elsewhere, "000-1742"), Guid.Parse("0199b0c4-0000-7000-8000-000000000001")))
            .IsSuccess.ShouldBeTrue("unique within a seller, not across them");
    }

    [Fact]
    public async Task A_barcode_names_one_product_of_a_seller_until_that_one_is_withdrawn()
    {
        Guid first = await PublishedAsync(barcodes: ["1", "2"]);
        Guid second = await PublishedAsync();

        Result refused = await SendAsync(Identify(second, null, "2", "3"));
        refused.Error.ShouldBe(ProductErrors.BarcodeTaken("2"));
        refused.Error!.Description.ShouldContain("'2'");
        (await SendAsync(
                new PublishProductCommand(Guid.CreateVersion7(), "Oak desk", null, 1m, "EUR", Barcodes: ["1"])))
            .Error.ShouldBe(ProductErrors.BarcodeTaken("1"));

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), first))).IsSuccess.ShouldBeTrue();

        (await SendAsync(Identify(second, null, "2", "3"))).IsSuccess.ShouldBeTrue();
        (await BarcodesAsync(first)).ShouldBe(2, "a withdrawn product keeps its own");
    }

    [Fact]
    public async Task Identifiers_that_differ_in_case_are_two()
    {
        Guid first = await PublishedAsync(barcodes: ["abc", "ABC"]);
        Guid second = await PublishedAsync();
        (await SendAsync(Identify(first, "sku-a", "abc", "ABC"))).IsSuccess.ShouldBeTrue();

        (await SendAsync(Identify(second, "SKU-A", "Abc"))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Two_concurrent_claims_of_one_identifier_end_in_one_success_and_one_refusal()
    {
        // Without the range lock both pass the check, and the loser meets the unique index as an unhandled fault.
        for (int round = 0; round < 10; round++)
        {
            Guid first = await PublishedAsync();
            Guid second = await PublishedAsync();
            string externalId = $"race-{round}";

            Result[] results = await Task.WhenAll(
                Task.Run(() => SendAsync(Identify(first, externalId, externalId))),
                Task.Run(() => SendAsync(Identify(second, externalId, externalId))));

            results.Count(r => r.IsSuccess).ShouldBe(1);
            results.Single(r => r.IsFailure).Error.ShouldBe(ProductErrors.ExternalIdTaken);
        }
    }

    [Fact]
    public async Task Two_concurrent_identifies_each_replace_the_barcodes_whole_rather_than_merging()
    {
        // A draft raises no event (ADR-293), and its accounting name is already set, so neither identify below
        // touches the product's row or its version.
        Guid productId = (await SendAsync(new DraftProductCommand(Guid.CreateVersion7(), "Oak desk"))).Value;
        (await SendAsync(Identify(productId, null))).IsSuccess.ShouldBeTrue();
        // Another product's barcode, between the two, bounds the range the gate holds.
        await PublishedAsync(barcodes: ["3"]);
        CancellationToken ct = TestContext.Current.CancellationToken;

        await using SqlConnection gate = new(fixture.ConnectionString);
        await gate.OpenAsync(ct);
        await using SqlTransaction held = (SqlTransaction)await gate.BeginTransactionAsync(ct);
        await using SqlCommand hold = new(
            """
            SELECT ProductId
            FROM catalog.ProductBarcodes WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND Barcode = N'1';
            SELECT CAST(@@SPID AS int);
            """,
            gate,
            held);
        hold.Parameters.AddWithValue("@seller", Seller);
        int session;
        await using (SqlDataReader reader = await hold.ExecuteReaderAsync(ct))
        {
            (await reader.NextResultAsync(ct)).ShouldBeTrue();
            (await reader.ReadAsync(ct)).ShouldBeTrue();
            session = reader.GetInt32(0);
        }

        // The first identify is held at its barcode's range, inside its transaction, with the product loaded; the
        // second, unlocked, would load the same empty set and commit before it.
        Task<Result> earlier = SendAsync(Identify(productId, null, "1"));
        while (!earlier.IsCompleted && await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = {0}",
            session) == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }

        earlier.IsCompleted.ShouldBeFalse("the first identify ended before it reached the gate");
        Task<Result> later = SendAsync(Identify(productId, null, "5"));
        await Task.WhenAny(later, Task.Delay(TimeSpan.FromSeconds(2), ct));
        await held.RollbackAsync(ct);

        (await earlier).IsSuccess.ShouldBeTrue();
        (await later).IsSuccess.ShouldBeTrue();
        // The later identify waited for the earlier one, read its barcodes and replaced them.
        (await BarcodesAsync(productId)).ShouldBe(1);
    }

    [Fact]
    public async Task Another_sellers_product_and_a_withdrawn_one_take_neither_write()
    {
        Guid productId = await PublishedAsync();
        var stranger = Guid.CreateVersion7();

        // A 404, not a 403, which would confirm the product exists (ADR-074, §11.4).
        (await SendAsync(Identify(productId, "000-1742"), stranger)).Error.ShouldBe(ProductErrors.NotFound);
        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), productId, 5), stranger))
            .Error.ShouldBe(ProductErrors.NotFound);

        (await SendAsync(new WithdrawProductCommand(Guid.CreateVersion7(), productId))).IsSuccess.ShouldBeTrue();

        (await SendAsync(Identify(productId, "000-1742"))).Error.ShouldBe(ProductErrors.Withdrawn);
        (await SendAsync(new SetShelfLifeMarginCommand(Guid.CreateVersion7(), productId, 5)))
            .Error.ShouldBe(ProductErrors.Withdrawn);
    }
}
