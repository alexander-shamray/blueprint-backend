using System.Net;
using System.Net.Http.Json;
using Payments.Application.Intents.GetPaymentAction;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-235's action read through its endpoint: the order's own customer, and nobody else.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PaymentActionEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Url = "https://pay.invalid/checkout/abc";

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_owner_reads_the_action_of_a_pending_payment()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        DateTimeOffset expires = DateTimeOffset.UtcNow.AddMinutes(15);
        await SeedAsync(order, customer, "Pending", "redirect", Url, expires);

        using HttpClient client = As(customer);

        PaymentActionView? view = await client.GetFromJsonAsync<PaymentActionView>(
            $"/v1/payments/{order}/action",
            TestContext.Current.CancellationToken);

        view.ShouldNotBeNull();
        view.Kind.ShouldBe("redirect");
        view.Value.ShouldBe(Url);
        view.ExpiresAt.ShouldBe(expires, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Another_customer_gets_404_and_not_403()
    {
        // A 403 would say the order exists and is being paid for.
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, Guid.CreateVersion7(), "Pending", "redirect", Url, Later());

        using HttpClient client = As(Guid.CreateVersion7());

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_admin_permission_alone_does_not_read_another_customers_action()
    {
        // The value is the payer's to use; an operator reads the kind through the admin view.
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, Guid.CreateVersion7(), "Pending", "redirect", Url, Later());

        using HttpClient client = As(Guid.CreateVersion7());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, PaymentsPermissions.Admin);

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_caller_whose_subject_is_not_a_guid_gets_404_and_not_500()
    {
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, Guid.CreateVersion7(), "Pending", "redirect", Url, Later());

        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "service-account-1");

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_unauthenticated_caller_gets_401()
    {
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, Guid.CreateVersion7(), "Pending", "redirect", Url, Later());

        using HttpClient client = fixture.Factory.CreateClient();

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("Authorised")]
    [InlineData("Declined")]
    [InlineData("Cancelled")]
    public async Task A_payment_that_is_no_longer_pending_is_not_found(string status)
    {
        // The domain clears the action with the status; the statement does not rely on it.
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await SeedAsync(order, customer, status, "redirect", Url, Later());

        using HttpClient client = As(customer);

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_pending_payment_with_no_action_yet_is_not_found()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await SeedAsync(order, customer, "Pending", "redirect", Url, Later());
        await fixture.ExecuteAsync(
            """
            UPDATE payments.PaymentIntents
            SET ActionKind = NULL, ActionValue = NULL, ActionExpiresAt = NULL, Reference = NULL
            WHERE OrderId = {0}
            """,
            order);

        using HttpClient client = As(customer);

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_expired_action_is_not_found()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await SeedAsync(order, customer, "Pending", "display", "CODE-1", DateTimeOffset.UtcNow.AddSeconds(-1));

        using HttpClient client = As(customer);

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_erased_payers_order_is_not_found()
    {
        // §16.3 leaves the empty id on the record, which no caller's subject equals.
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await SeedAsync(order, customer, "Pending", "redirect", Url, Later());
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentOrders SET CustomerId = {1}, ErasedUnder = N'[]' WHERE OrderId = {0}",
            order,
            Guid.Empty);

        using HttpClient client = As(customer);

        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_repriced_orders_action_is_its_live_attempts()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await SeedAsync(order, customer, "Pending", "redirect", Url, Later());
        using HttpClient client = As(customer);
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentOrders SET Attempt = 2, EndedAttempt = 1 WHERE OrderId = {0}",
            order);

        // The first row keeps its action here, so only the attempt's number can hide it.
        (await StatusAsync(client, order)).ShouldBe(HttpStatusCode.NotFound, "the next attempt is not open yet");

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue,
                 ActionExpiresAt, CreatedAt)
            VALUES ({0}, -1, 'Pending', 56, 'EUR', 'default', 'psp_a2', 'redirect', {1}, {2}, SYSDATETIMEOFFSET());
            """,
            order,
            Url + "-2",
            Later());
        PaymentActionView? view = await client.GetFromJsonAsync<PaymentActionView>(
            $"/v1/payments/{order}/action",
            TestContext.Current.CancellationToken);

        view.ShouldNotBeNull().Value.ShouldBe(Url + "-2");
    }

    [Fact]
    public async Task A_sequence_below_zero_is_a_400()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await SeedAsync(order, customer, "Pending", "redirect", Url, Later());
        using HttpClient client = As(customer);

        HttpResponseMessage response = await client.GetAsync(
            $"/v1/payments/{order}/action?sequence=-1",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_is_never_cached(bool found)
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        if (found)
            await SeedAsync(order, customer, "Pending", "redirect", Url, Later());

        using HttpClient client = As(customer);

        HttpResponseMessage response = await client.GetAsync(
            $"/v1/payments/{order}/action",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(found ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        response.Headers.CacheControl.ShouldNotBeNull();
        response.Headers.CacheControl.NoStore.ShouldBeTrue("the value is a bearer's, and no cache may keep it");
    }

    private static DateTimeOffset Later() => DateTimeOffset.UtcNow.AddMinutes(15);

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Guid order) =>
        (await client.GetAsync($"/v1/payments/{order}/action", TestContext.Current.CancellationToken)).StatusCode;

    private HttpClient As(Guid customer)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, customer.ToString());

        return client;
    }

    /// <summary>Seeds the tables directly, so a status the domain would have cleared still holds an action.</summary>
    private Task SeedAsync(
        Guid order,
        Guid customer,
        string status,
        string kind,
        string value,
        DateTimeOffset expires) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt)
            VALUES ({0}, {2}, 42.10, 'EUR', 'default', 'psp_a', {3}, {4}, {5}, SYSDATETIMEOFFSET());
            """,
            order,
            customer,
            status,
            kind,
            value,
            expires);
}
