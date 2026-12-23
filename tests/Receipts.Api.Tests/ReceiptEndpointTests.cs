using System.Net;
using System.Net.Http.Json;
using Receipts.Application.Orders.GetReceipts;
using Receipts.TestSupport;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>ADR-366's read through its endpoint: the order's own customer, and staff who may read any.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ReceiptEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string VerificationUrl = "https://fiscal.invalid/r/1";

    private readonly Guid _order = Guid.CreateVersion7();
    private readonly Guid _customer = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_customer_reads_every_receipt_of_their_order_the_sales_first()
    {
        Guid refund = Guid.CreateVersion7();
        await SeedOrderAsync(_order, _customer);
        await SeedReceiptAsync(_order, "Refund", "Pending", refund, 5m, dueMinutesAgo: 30);
        await SeedReceiptAsync(_order, "Sale", "Issued", null, 90m, dueMinutesAgo: 10);

        using HttpClient client = As(_customer);
        OrderReceiptsView view = await ReadAsync(client);

        view.OrderId.ShouldBe(_order);
        view.Receipts.Count.ShouldBe(2);

        ReceiptView sale = view.Receipts[0];
        sale.Kind.ShouldBe("sale");
        sale.State.ShouldBe("issued");
        sale.RefundId.ShouldBeNull();
        sale.Amount.ShouldBe(90m);
        sale.Currency.ShouldBe("EUR");
        sale.FiscalReference.ShouldBe("F-1");
        sale.VerificationUrl.ShouldBe(VerificationUrl);
        sale.VerificationCode.ShouldBe("CODE");
        sale.IssuedAt.ShouldNotBeNull();

        ReceiptView refunded = view.Receipts[1];
        refunded.Kind.ShouldBe("refund");
        refunded.State.ShouldBe("pending");
        refunded.RefundId.ShouldBe(refund);
        refunded.FiscalReference.ShouldBeNull();
    }

    [Fact]
    public async Task An_order_that_owes_no_receipt_yet_answers_with_none()
    {
        await SeedOrderAsync(_order, _customer);

        using HttpClient client = As(_customer);

        (await ReadAsync(client)).Receipts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Another_customers_order_and_one_that_does_not_exist_are_one_answer()
    {
        await SeedOrderAsync(_order, Guid.CreateVersion7());

        using HttpClient client = As(_customer);

        (await StatusAsync(client, _order)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(client, Guid.CreateVersion7())).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_order_whose_packing_named_no_customer_is_nobodys()
    {
        await SeedOrderAsync(_order, null);

        using HttpClient client = As(_customer);

        (await StatusAsync(client, _order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_erased_customers_order_is_nobodys_even_to_the_empty_subject()
    {
        await SeedOrderAsync(_order, Guid.Empty);

        using HttpClient client = As(Guid.Empty);

        (await StatusAsync(client, _order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Staff_read_any_order_and_why_a_receipt_was_refused()
    {
        await SeedOrderAsync(_order, _customer);
        await SeedReceiptAsync(_order, "Sale", "Refused", null, 90m, dueMinutesAgo: 10);

        using HttpClient staff = As(Guid.CreateVersion7(), ReceiptsPermissions.Admin);
        using HttpClient customer = As(_customer);

        ReceiptView read = (await ReadAsync(staff)).Receipts.ShouldHaveSingleItem();
        read.State.ShouldBe("refused");
        read.RefusalReason.ShouldBe("bad_line");
        (await ReadAsync(customer)).Receipts.ShouldHaveSingleItem().RefusalReason
            .ShouldBeNull("the code is for whoever mends it");
    }

    [Fact]
    public async Task Another_permission_reads_no_other_customers_order()
    {
        await SeedOrderAsync(_order, _customer);

        using HttpClient client = As(Guid.CreateVersion7(), "payments:admin");

        (await StatusAsync(client, _order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_subject_that_is_not_a_guid_gets_404_and_not_500()
    {
        await SeedOrderAsync(_order, _customer);

        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "service-account-1");

        (await StatusAsync(client, _order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_unauthenticated_caller_gets_401()
    {
        await SeedOrderAsync(_order, _customer);

        using HttpClient client = fixture.Factory.CreateClient();

        (await StatusAsync(client, _order)).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_is_never_cached(bool found)
    {
        if (found)
            await SeedOrderAsync(_order, _customer);

        using HttpClient client = As(_customer);
        HttpResponseMessage response = await client.GetAsync(
            $"/v1/receipts/{_order}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(found ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        response.Headers.CacheControl.ShouldNotBeNull();
        response.Headers.CacheControl.NoStore.ShouldBeTrue("whoever holds a verification value can open the receipt");
    }

    private HttpClient As(Guid subject, string? permission = null)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, subject.ToString());
        if (permission is not null)
            client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, permission);

        return client;
    }

    private async Task<OrderReceiptsView> ReadAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<OrderReceiptsView>(
            $"/v1/receipts/{_order}",
            TestContext.Current.CancellationToken)).ShouldNotBeNull();

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Guid order) =>
        (await client.GetAsync($"/v1/receipts/{order}", TestContext.Current.CancellationToken)).StatusCode;

    private Task SeedOrderAsync(Guid order, Guid? customer) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO receipts.Orders (OrderId, CustomerId, TotalAmount, Currency, PackedAt)
            VALUES ({0}, CAST(NULLIF({1}, '') AS uniqueidentifier), 90, 'EUR', SYSDATETIMEOFFSET())
            """,
            order,
            customer?.ToString() ?? "");

    private Task SeedReceiptAsync(
        Guid order,
        string kind,
        string state,
        Guid? refund,
        decimal amount,
        int dueMinutesAgo) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO receipts.Receipts
                (ReceiptId, OrderId, Kind, State, RefundId, Amount, Currency, DueAt, Attempts, EndedAt, IssuedAt,
                 FiscalReference, VerificationUrl, VerificationCode, RefusalReason)
            SELECT NEWID(), {0}, {1}, {2}, CAST(NULLIF({3}, '') AS uniqueidentifier), {4}, 'EUR',
                DATEADD(MINUTE, -{5}, SYSDATETIMEOFFSET()), 1,
                CASE WHEN {2} <> 'Pending' THEN SYSDATETIMEOFFSET() END,
                CASE WHEN {2} = 'Issued' THEN SYSDATETIMEOFFSET() END,
                CASE WHEN {2} = 'Issued' THEN 'F-1' END,
                CASE WHEN {2} = 'Issued' THEN {6} END,
                CASE WHEN {2} = 'Issued' THEN 'CODE' END,
                CASE WHEN {2} = 'Refused' THEN 'bad_line' END
            """,
            order,
            kind,
            state,
            refund?.ToString() ?? "",
            amount,
            dueMinutesAgo,
            VerificationUrl);
}
