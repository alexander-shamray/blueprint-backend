using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V2;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Api.Endpoints;
using Ordering.Application.Carts.AddRunningOut;
using Ordering.Application.Orders;
using Ordering.Application.Privacy.ErasePersonalData;
using Ordering.Application.RegularPurchases;
using Ordering.Application.RegularPurchases.GetRegularPurchases;
using Ordering.Application.RegularPurchases.SetRegularPurchaseSettings;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.Infrastructure.Persistence;
using Ordering.Infrastructure.RegularPurchases;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>A customer's regular purchases, from their orders through the real tables to the cart and to their end
/// (ADR-353).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RegularPurchaseTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Caller = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly Guid Stranger = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private readonly Guid _milk = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Confirmed_orders_make_a_profile_that_says_how_often_and_until_when()
    {
        await NameAsync(_milk, "Milk");
        await OrderAsync(daysAgo: 28, _milk, 2m);
        await OrderAsync(daysAgo: 18, _milk, 2m);
        Guid last = await OrderAsync(daysAgo: 8, _milk, 2m);

        await ConfirmedAsync(last);

        RegularPurchasesView view = await ReadAsync(Caller);
        view.Recorded.ShouldBeTrue();
        RegularPurchaseView milk = view.Products.ShouldHaveSingleItem();
        milk.ProductId.ShouldBe(_milk);
        milk.ProductName.ShouldBe("Milk");
        milk.Unit.ShouldBe(UnitsOfMeasure.Piece);
        milk.PurchaseDays.ShouldBe(3);
        milk.IntervalDays.ShouldBe(10m);
        milk.LastQuantity.ShouldBe(2m);
        (milk.RunsOutAt - milk.LastBoughtAt).TotalDays.ShouldBe(10, 0.01);
        milk.Supply.ShouldBe(SupplyCodes.RunningOut);
        (await ReadAsync(Stranger)).Products.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_not_confirmed_counts_for_nothing_and_two_in_one_day_are_one_purchase()
    {
        await OrderAsync(daysAgo: 28, _milk, 1m, nameof(OrderStatus.AwaitingPayment));
        await OrderAsync(daysAgo: 18, _milk, 1m);
        await OrderAsync(daysAgo: 8, _milk, 1m);
        Guid last = await OrderAsync(daysAgo: 8, _milk, 1m);

        await ConfirmedAsync(last);
        (await ReadAsync(Caller)).Products.ShouldBeEmpty();

        await OrderAsync(daysAgo: 38, _milk, 1m, nameof(OrderStatus.Shipped));
        await ConfirmedAsync(last);

        RegularPurchaseView milk = (await ReadAsync(Caller)).Products.ShouldHaveSingleItem();
        milk.PurchaseDays.ShouldBe(3);
        milk.LastQuantity.ShouldBe(2m, "both orders of the day are one purchase");
    }

    [Fact]
    public async Task An_order_cancelled_after_it_was_confirmed_is_taken_out_whatever_order_the_events_come_in()
    {
        await OrderAsync(daysAgo: 28, _milk, 1m);
        await OrderAsync(daysAgo: 18, _milk, 1m);
        Guid last = await OrderAsync(daysAgo: 8, _milk, 1m);
        await ConfirmedAsync(last);
        (await ReadAsync(Caller)).Products.ShouldHaveSingleItem();

        await fixture.ExecuteAsync("UPDATE ordering.Orders SET Status = 'Cancelled' WHERE Id = {0}", last);
        await ProjectAsync(
            last,
            new OrderCancelledDomainEvent(
                new OrderId(last),
                new CustomerId(Caller),
                CancellationReason.CustomerRequest,
                CancellationOrigin.User,
                [],
                DateTimeOffset.UtcNow));
        (await ReadAsync(Caller)).Products.ShouldBeEmpty();

        await ConfirmedAsync(last);
        (await ReadAsync(Caller)).Products.ShouldBeEmpty("a late event reads the orders as they are now");
    }

    [Fact]
    public async Task Switching_off_erases_the_profile_and_keeps_it_away_until_it_is_switched_on()
    {
        using HttpClient client = Authenticated(Caller);
        Guid last = await BuyMilkRegularlyAsync();

        RegularPurchasesView off = await SwitchAsync(client, false);

        off.Recorded.ShouldBeFalse();
        off.Products.ShouldBeEmpty();
        (await RowsAsync()).ShouldBe(0, "switching off erases, and does not hide");
        await ConfirmedAsync(last);
        (await RowsAsync()).ShouldBe(0);
        (await SwitchAsync(client, false)).Recorded.ShouldBeFalse();
        (await RemindersAsync()).ShouldBe(0, "what they were reminded of goes with it");

        RegularPurchasesView on = await SwitchAsync(client, true);
        on.Recorded.ShouldBeTrue();
        on.Products.ShouldHaveSingleItem().ProductId.ShouldBe(_milk);
    }

    [Fact]
    public async Task A_setting_left_out_is_refused_and_switches_nothing_off()
    {
        using HttpClient client = Authenticated(Caller);
        await BuyMilkRegularlyAsync();

        HttpResponseMessage refused =
            await client.PutAsJsonAsync("/v1/orders/regular-purchases/settings", new { }, Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadAsync(Caller)).Products.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task What_is_running_out_goes_into_the_cart_once()
    {
        using HttpClient client = Authenticated(Caller);
        await BuyMilkRegularlyAsync();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, 'EUR', 1.50, 1, SYSDATETIMEOFFSET());
            """,
            _milk);

        FilledCart filled = await FillAsync(client);

        filled.ProductsAdded.ShouldBe([_milk]);
        filled.ProductsLeftOut.ShouldBeEmpty();
        filled.Cart.Quote.ShouldNotBeNull().Total.ShouldBe(3m);
        (await FillAsync(client)).Cart.Version.ShouldBe(filled.Cart.Version);
    }

    [Fact]
    public async Task An_erasure_deletes_the_profile_and_the_choice_and_a_late_event_brings_neither_back()
    {
        using HttpClient client = Authenticated(Caller);
        using HttpClient stranger = Authenticated(Stranger);
        Guid last = await BuyMilkRegularlyAsync();
        await SwitchAsync(stranger, false);

        (await EraseAsync(Guid.CreateVersion7(), Caller))
            .ShouldBe(5, "three orders, one regular purchase and its reminder");
        (await EraseAsync(Guid.CreateVersion7(), Stranger)).ShouldBe(1, "the choice alone");

        (await RowsAsync()).ShouldBe(0);
        (await RemindersAsync()).ShouldBe(0);
        (await OptOutsAsync()).ShouldBe(0);
        await ConfirmedAsync(last);
        (await RowsAsync()).ShouldBe(0, "the order names nobody now");
    }

    [Fact]
    public async Task A_reissued_erasure_leaves_a_choice_made_under_it()
    {
        using HttpClient client = Authenticated(Caller);
        Guid request = Guid.CreateVersion7();
        await EraseAsync(request, Caller);
        await SwitchAsync(client, false);

        await EraseAsync(request, Caller);

        (await ReadAsync(Caller)).Recorded.ShouldBeFalse("a reissue must not switch the profile back on");
    }

    [Fact]
    public async Task A_product_not_bought_for_the_window_is_deleted_and_a_younger_one_kept()
    {
        await BuyMilkRegularlyAsync();
        TimeSpan window = fixture.Factory.Services.GetRequiredService<RegularPurchaseOptions>().Window;
        const string Copy =
            """
            INSERT INTO ordering.RegularPurchases
                (CustomerId, ProductId, PurchaseDays, FirstBoughtAt, LastBoughtAt, LastQuantity, RunsOutAt)
            SELECT CustomerId, NEWID(), PurchaseDays, FirstBoughtAt, {0}, LastQuantity, RunsOutAt
            FROM ordering.RegularPurchases
            WHERE ProductId = {1};
            """;
        await fixture.ExecuteAsync(Copy, DateTimeOffset.UtcNow - window - TimeSpan.FromMinutes(1), _milk);

        int deleted = await fixture.Factory.Services.GetRequiredService<ForgottenPurchaseService>().DeleteAsync(Ct);

        deleted.ShouldBe(1);
        (await ReadAsync(Caller)).Products.ShouldHaveSingleItem().ProductId.ShouldBe(_milk);
    }

    [Fact]
    public async Task A_customer_is_reminded_once_until_they_buy_it_again_and_the_event_names_no_product()
    {
        Guid last = await BuyMilkRegularlyAsync();

        (await RemindAsync()).ShouldBe(1);
        (await RemindAsync()).ShouldBe(0);
        await ConfirmedAsync(last);
        (await RemindAsync()).ShouldBe(0, "the profile is derived again and the purchase is the same");

        string payload = (await RemindersRaisedAsync()).ShouldHaveSingleItem();
        RegularPurchasesRunningOut raised =
            JsonSerializer.Deserialize<RegularPurchasesRunningOut>(payload, fixture.OutboxJson.Options)
                .ShouldNotBeNull();
        raised.CustomerId.ShouldBe(Caller);
        raised.CorrelationId.ShouldBe(raised.ReminderId);
        payload.ShouldNotContain(_milk.ToString(), Case.Insensitive);

        await ConfirmedAsync(await OrderAsync(daysAgo: 7, _milk, 0.5m));
        (await RemindAsync()).ShouldBe(1);
        (await RemindersRaisedAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Two_passes_at_once_raise_one_reminder()
    {
        await BuyMilkRegularlyAsync();

        await Task.WhenAll(RemindAsync(), RemindAsync());

        (await RemindersRaisedAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_customer_who_switched_the_profile_off_is_reminded_of_nothing()
    {
        using HttpClient client = Authenticated(Caller);
        await BuyMilkRegularlyAsync();
        await SwitchAsync(client, false);

        await RemindAsync();

        (await RemindersRaisedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_reminder_whose_profile_is_gone_is_deleted_by_the_pass_and_raises_nothing()
    {
        await BuyMilkRegularlyAsync();
        await fixture.ExecuteAsync("DELETE FROM ordering.RegularPurchases");

        await RemindAsync();

        (await RemindersAsync()).ShouldBe(0);
        (await RemindersRaisedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_reminder_of_a_customer_who_bought_nothing_for_the_window_is_deleted()
    {
        await BuyMilkRegularlyAsync();
        TimeSpan window = fixture.Factory.Services.GetRequiredService<RegularPurchaseOptions>().Window;
        ForgottenPurchaseService pass = fixture.Factory.Services.GetRequiredService<ForgottenPurchaseService>();
        (await pass.DeleteAsync(Ct)).ShouldBe(0);

        await fixture.ExecuteAsync(
            "UPDATE ordering.RunningOutReminders SET LastBoughtAt = {0}",
            DateTimeOffset.UtcNow - window - TimeSpan.FromMinutes(1));

        (await pass.DeleteAsync(Ct)).ShouldBe(1);
        (await RemindersAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task The_profile_takes_the_permission_placing_an_order_takes()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        (await client.GetAsync("/v1/orders/regular-purchases", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Caller.ToString());
        (await client.GetAsync("/v1/orders/regular-purchases", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private async Task<Guid> BuyMilkRegularlyAsync()
    {
        await OrderAsync(daysAgo: 28, _milk, 2m);
        await OrderAsync(daysAgo: 18, _milk, 2m);
        Guid last = await OrderAsync(daysAgo: 8, _milk, 2m);
        await ConfirmedAsync(last);
        (await RowsAsync()).ShouldBe(1, "the rest of the test is about a profile that exists");

        return last;
    }

    private Task ConfirmedAsync(Guid order) =>
        ProjectAsync(
            order,
            new OrderConfirmedDomainEvent(
                new OrderId(order),
                new CustomerId(Caller),
                PaymentReference.Of("pay-1"),
                Domain.Common.Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
                Domain.Common.Money.Of(1m, "EUR"),
                [],
                [],
                DateTimeOffset.UtcNow));

    /// <summary>Delivers the event over the outbox's <c>Local</c> lane, as a commit's own events are (§9.4).</summary>
    private async Task ProjectAsync(Guid order, object domainEvent)
    {
        await fixture.StageOutboxAsync(
            [OutboxMessage.Stage(domainEvent, OutboxLane.Local, order, fixture.MessageTypes, fixture.OutboxJson)]);

        await fixture.ProcessOutboxBatchAsync();
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OutboxMessages WHERE ProcessedAt IS NULL"))
            .ShouldBe(0, "a handler that failed leaves its row, and the profile unchanged for the wrong reason");
    }

    private async Task<int> EraseAsync(Guid request, Guid subject)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new ErasePersonalDataCommand(request, subject), Ct)).Value;
    }

    private async Task<RegularPurchasesView> ReadAsync(Guid caller)
    {
        using HttpClient client = Authenticated(caller);

        return (await client.GetFromJsonAsync<RegularPurchasesView>("/v1/orders/regular-purchases", Ct))
            .ShouldNotBeNull();
    }

    private static async Task<RegularPurchasesView> SwitchAsync(HttpClient client, bool recorded)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync(
            "/v1/orders/regular-purchases/settings",
            new SetRegularPurchaseSettingsCommand(recorded),
            Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<RegularPurchasesView>(Ct)).ShouldNotBeNull();
    }

    private static async Task<FilledCart> FillAsync(HttpClient client)
    {
        HttpResponseMessage response =
            await client.PostAsJsonAsync("/v1/cart/running-out", new AddRunningOutCommand("EUR"), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<FilledCart>(Ct)).ShouldNotBeNull();
    }

    private HttpClient Authenticated(Guid caller)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, caller.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        return client;
    }

    private Task<int> RowsAsync() =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.RegularPurchases");

    private Task<int> RemindAsync() =>
        fixture.Factory.Services.GetRequiredService<RunningOutReminderService>().RunOnceAsync(Ct);

    private Task<int> RemindersAsync() =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.RunningOutReminders");

    /// <summary>The payload of each reminder the outbox holds for the broker.</summary>
    private async Task<IReadOnlyList<string>> RemindersRaisedAsync()
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        string type = fixture.MessageTypes.NameOf(typeof(RegularPurchasesRunningOut));

        return await scope.ServiceProvider
            .GetRequiredService<OrderingDbContext>()
            .OutboxMessages
            .Where(m => m.MessageType == type && m.Lane == OutboxLane.Broker)
            .Select(m => m.Payload)
            .ToListAsync(Ct);
    }

    private Task<int> OptOutsAsync() =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.RegularPurchaseOptOuts");

    private Task NameAsync(Guid product, string name) =>
        fixture.ExecuteAsync(
            "INSERT INTO ordering.Products (ProductId, Name, NamedAt) VALUES ({0}, {1}, SYSDATETIMEOFFSET())",
            product,
            name);

    /// <summary>An order of one line as its table holds it, at midday so that a day's orders share its date.</summary>
    private async Task<Guid> OrderAsync(
        int daysAgo,
        Guid product,
        decimal quantity,
        string status = nameof(OrderStatus.Confirmed))
    {
        Guid order = Guid.CreateVersion7();
        DateTimeOffset midday = new(DateTimeOffset.UtcNow.UtcDateTime.Date.AddHours(12), TimeSpan.Zero);
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.Orders
                (Id, CustomerId, Status, PlacedAt, Currency, ShipToLine1, ShipToCity, ShipToPostalCode, ShipToCountry)
            VALUES ({0}, {1}, {2}, {3}, 'EUR', '1 Test Street', 'Almaty', '050000', 'KZ');

            INSERT INTO ordering.OrderLines (Id, OrderId, ProductId, Quantity, UnitPriceAmount, UnitPriceCurrency)
            VALUES (NEWID(), {0}, {4}, {5}, 1.50, 'EUR');
            """,
            order,
            Caller,
            status,
            midday.AddDays(-daysAgo),
            product,
            quantity);

        return order;
    }
}
