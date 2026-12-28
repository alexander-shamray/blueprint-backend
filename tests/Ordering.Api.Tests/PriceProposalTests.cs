using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Api.Endpoints;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>A new price on an unpaid order, answered over HTTP against a real database by the order's customer and by
/// nobody else.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PriceProposalTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Buyer = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static readonly Guid Stranger = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static readonly ProductId Lamp = ProductId.New();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_accepted_price_is_the_orders_and_begins_another_payment()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();

        (await AnswerAsync(order, proposal, "accept", Buyer)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await AnswerAsync(order, proposal, "accept", Buyer))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent, "a retry finds it accepted");
        await RefusedAsync(await AnswerAsync(order, proposal, "decline", Buyer));

        Order accepted = await ReadAsync(order);
        accepted.Total.ShouldBe(Money.Of(120m, "EUR"));
        accepted.PaymentAttempt.ShouldBe(2);
        accepted.Status.ShouldBe(OrderStatus.AwaitingPayment);
        PriceProposal kept = accepted.PriceProposals.ShouldHaveSingleItem();
        kept.State.ShouldBe(ProposalState.Accepted);
        kept.ClosedAt.ShouldNotBeNull();
        kept.Lines.ShouldHaveSingleItem().ShouldBe(new ProposedLinePrice(order.Lines[0].Id, 100m, 120m));
        (await PublishedAsync()).ShouldBe(["OrderPriceProposalClosed", "OrderRepriced"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_declined_price_ends_the_order()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();

        (await AnswerAsync(order, proposal, "decline", Buyer)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await AnswerAsync(order, proposal, "decline", Buyer)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(await AnswerAsync(order, proposal, "accept", Buyer));

        Order declined = await ReadAsync(order);
        declined.Status.ShouldBe(OrderStatus.Cancelled);
        declined.Total.ShouldBe(Money.Of(100m, "EUR"));
        (await PublishedAsync()).ShouldBe(["OrderPriceProposalClosed", "OrderCancelled"], ignoreOrder: true);
    }

    [Fact]
    public async Task Nobody_but_the_orders_customer_answers_not_even_an_administrator()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();
        string everything = $"{OrderingPermissions.Write} orders:admin {OrderingPermissions.Fulfil}";

        foreach (string answer in new[] { "accept", "decline" })
        {
            (await AnswerAsync(order, proposal, answer, Stranger, everything))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound, "as an order that does not exist");
            (await AnswerAsync(order, proposal, answer, Buyer, OrderingPermissions.Cancel))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await AnswerAsync(order, proposal, answer, caller: null))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await AnswerAsync(order, Guid.CreateVersion7(), "accept", Buyer))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadAsync(order)).OpenPriceProposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_price_past_its_deadline_cannot_be_accepted_while_the_wait_s_end_is_on_the_way()
    {
        (Order order, Guid proposal) = await SeedProposedAsync(DateTimeOffset.UtcNow.AddMinutes(-11));

        await RefusedAsync(await AnswerAsync(order, proposal, "accept", Buyer));

        (await ReadAsync(order)).PaymentAttempt.ShouldBe(1);
    }

    [Fact]
    public async Task Two_answers_at_once_leave_one_outcome()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();

        HttpResponseMessage[] answers = await Task.WhenAll(
            AnswerAsync(order, proposal, "accept", Buyer),
            AnswerAsync(order, proposal, "decline", Buyer));

        answers.Count(a => a.StatusCode is HttpStatusCode.NoContent).ShouldBe(1);
        answers.Single(a => a.StatusCode is not HttpStatusCode.NoContent)
            .StatusCode.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity);
        bool accepted = answers[0].StatusCode is HttpStatusCode.NoContent;
        Order left = await ReadAsync(order);
        left.Status.ShouldBe(accepted ? OrderStatus.AwaitingPayment : OrderStatus.Cancelled);
        left.PriceProposals.ShouldHaveSingleItem()
            .State.ShouldBe(accepted ? ProposalState.Accepted : ProposalState.Declined);
        (await PublishedAsync()).Count(m => m == "OrderPriceProposalClosed").ShouldBe(1);
    }

    // The opening changes no column of the order, so without its row version both of these would commit: a cancelled
    // order with a question open, and two questions.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_price_cannot_be_proposed_beside_a_cancellation_or_another_proposal(bool cancelled)
    {
        Order order = await SeedAsync();
        await using AsyncServiceScope one = fixture.Factory.Services.CreateAsyncScope();
        await using AsyncServiceScope other = fixture.Factory.Services.CreateAsyncScope();
        Order first = await LoadAsync(one, order);
        Order second = await LoadAsync(other, order);

        if (cancelled)
            first.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, DateTimeOffset.UtcNow);
        else
            Reprice(first, DateTimeOffset.UtcNow);
        first.ClearDomainEvents();
        await SaveAsync(one);
        Reprice(second, DateTimeOffset.UtcNow);
        second.ClearDomainEvents();

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => SaveAsync(other));
        (await ReadAsync(order)).PriceProposals.Count.ShouldBe(cancelled ? 0 : 1);
    }

    // One lamp held at 100.00 for the fifteen minutes that have passed.
    private async Task<Order> SeedAsync(Action<Order>? change = null)
    {
        DateTimeOffset placed = DateTimeOffset.UtcNow.AddMinutes(-15);
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Order order = Order.Place(
            new CustomerId(Buyer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(Lamp, UnitsOfMeasure.Piece, 1m, Money.Of(100m, "EUR"), 0m)],
            "EUR",
            [],
            placed,
            hold: PriceHoldRules.Off with { Enabled = true });
        order.ConfirmStock(placed);
        change?.Invoke(order);
        order.ClearDomainEvents();
        scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.Add(order);
        await SaveAsync(scope);

        return order;
    }

    private async Task<(Order Order, Guid Proposal)> SeedProposedAsync(DateTimeOffset? proposedAt = null)
    {
        Order order = await SeedAsync(o => Reprice(o, proposedAt ?? DateTimeOffset.UtcNow));

        return (order, order.OpenPriceProposal!.Id.Value);
    }

    private static void Reprice(Order order, DateTimeOffset now) =>
        order.Reprice(
            2,
            order.Compare(
                new Dictionary<ProductId, CurrentPrice> { [Lamp] = new(120m, UnitsOfMeasure.Piece) },
                order.PricesIncludeTax),
            TimeSpan.FromMinutes(10),
            1000m,
            now);

    private async Task<Order> ReadAsync(Order order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await LoadAsync(scope, order);
    }

    private static async Task<Order> LoadAsync(AsyncServiceScope scope, Order order) =>
        (await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(order.Id, TestContext.Current.CancellationToken))!;

    private static Task<int> SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider
            .GetRequiredService<OrderingDbContext>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);

    /// <summary>The contracts staged for the broker, by their types' names.</summary>
    private async Task<string[]> PublishedAsync() =>
    [
        .. (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .Select(r => r.MessageType.Split('.')[^1].Split(',')[0])
    ];

    private static async Task RefusedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement problem =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe("order.proposal_closed");
    }

    private async Task<HttpResponseMessage> AnswerAsync(
        Order order,
        Guid proposal,
        string answer,
        Guid? caller,
        string permissions = OrderingPermissions.Write)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = new(
            HttpMethod.Post,
            $"/v1/orders/{order.Id.Value}/price-proposals/{proposal}/{answer}");
        if (caller is { } id)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, id.ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
