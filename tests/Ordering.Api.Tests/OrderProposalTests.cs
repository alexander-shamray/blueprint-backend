using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Api.Endpoints;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Application.Orders.Packing.GetPackingQueue;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>A proposal over HTTP and a real database: the packer makes it, the order's customer answers it, and nobody
/// else may (ADR-335).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderProposalTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Packer = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static readonly Guid Buyer = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static readonly DateTimeOffset Placed = DateTimeOffset.UtcNow.AddHours(-1);

    // Where Inventory holds the loaves.
    private static readonly LocationId Shelf = new(Guid.Parse("88888888-0000-0000-0000-000000000001"));

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_substitute_waits_for_the_customer_who_accepts_it_and_the_order_is_packed_to_it()
    {
        Order order = await SeedAsync();
        Guid wheat = await ProductAsync();
        Guid loaves = order.Lines[0].Id.Value;
        Guid amendment = Guid.CreateVersion7();
        await PackerAsync("POST", order, "/claim");

        (await AmendAsync(order, amendment, new AddedProduct(wheat, 3m, loaves)))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        PackingOrder asked = await ShowAsync(order);
        asked.Total.ShouldBe(7.50m, "the order is as it was");
        asked.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(3m);
        PackingProposal proposal = asked.Proposal.ShouldNotBeNull();
        proposal.ProposalId.ShouldBe(amendment);
        proposal.State.ShouldBe("open");
        proposal.Total.ShouldBe(7.20m);
        proposal.ExpiresAt.ShouldBe(proposal.ProposedAt.AddMinutes(5));
        proposal.ClosedAt.ShouldBeNull();
        proposal.Lines.Count.ShouldBe(2);
        proposal.Lines.Single(l => l.LineId == loaves).Quantity.ShouldBe(0m);
        PackingProposalLine substitute = proposal.Lines.Single(l => l.ProductId == wheat);
        substitute.ProductName.ShouldBe("Wheat bread");
        substitute.Quantity.ShouldBe(3m);
        substitute.Unit.ShouldBe(UnitsOfMeasure.Piece);
        substitute.ReplacesLineId.ShouldBe(loaves);
        (await QueueAsync()).Items.ShouldHaveSingleItem().ProposalOpen.ShouldBeTrue();

        await RefusedAsync(await PackerAsync("POST", order, "/packed"), "order.proposal_open");
        await RefusedAsync(
            await AmendAsync(order, Guid.CreateVersion7(), new AddedProduct(wheat, 1m)),
            "order.proposal_open");

        (await AnswerAsync(order, amendment, "accept", Buyer)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await AnswerAsync(order, amendment, "accept", Buyer))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent, "a retry finds it accepted");

        PackingOrder accepted = await ShowAsync(order);
        accepted.Total.ShouldBe(7.20m);
        accepted.Revision.ShouldBe(1);
        accepted.Lines.Single(l => l.ProductId == wheat).LineId.ShouldBe(substitute.LineId);
        accepted.Lines.Single(l => l.ProductId == wheat).LocationId.ShouldBe(Shelf.Value, "kept with the proposal");
        accepted.Proposal.ShouldNotBeNull().State.ShouldBe("accepted");
        accepted.Proposal.ClosedAt.ShouldNotBeNull();
        (await QueueAsync()).Items.ShouldHaveSingleItem().ProposalOpen.ShouldBeFalse();
        (await PackerAsync("POST", order, "/packed")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        string[] published = await PublishedAsync();
        published.ShouldBe(
            ["OrderAmendmentProposed", "OrderAmendmentAccepted", "OrderAmended", "OrderPacked"],
            ignoreOrder: true);
    }

    [Fact]
    public async Task A_declined_proposal_leaves_the_order_to_be_amended_otherwise()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();
        await PackerAsync("POST", order, "/claim");

        (await AnswerAsync(order, proposal, "decline", Buyer)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(await AnswerAsync(order, proposal, "accept", Buyer), "order.proposal_closed");

        PackingOrder shown = await ShowAsync(order);
        shown.Revision.ShouldBe(0);
        shown.Proposal.ShouldNotBeNull().State.ShouldBe("declined");
        (await PublishedAsync()).ShouldBe(["OrderAmendmentClosed"]);
        (await PackerAsync("POST", order, "/packed")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Nobody_but_the_orders_customer_answers_not_even_an_administrator()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();
        string everything = $"{OrderingPermissions.Write} orders:admin {OrderingPermissions.Fulfil}";

        foreach (string answer in new[] { "accept", "decline" })
        {
            (await AnswerAsync(order, proposal, answer, Packer, everything))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound, "as an order that does not exist");
            (await AnswerAsync(order, proposal, answer, Buyer, OrderingPermissions.Cancel))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await AnswerAsync(order, proposal, answer, caller: null))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await AnswerAsync(order, Guid.CreateVersion7(), "accept", Buyer))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadAsync(order)).OpenProposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_proposal_past_its_deadline_cannot_be_accepted_while_its_timer_is_on_the_way()
    {
        (Order order, Guid proposal) = await SeedProposedAsync(proposedAt: DateTimeOffset.UtcNow.AddMinutes(-6));

        await RefusedAsync(await AnswerAsync(order, proposal, "accept", Buyer), "order.proposal_closed");

        (await ReadAsync(order)).Revision.ShouldBe(0);
    }

    [Fact]
    public async Task A_packer_withdraws_the_proposal_it_names_and_no_later_one()
    {
        (Order order, Guid first) = await SeedProposedAsync();
        await RefusedAsync(await PackerAsync("DELETE", order, $"/proposals/{first}"), "order.not_claimed");
        await PackerAsync("POST", order, "/claim");

        (await PackerAsync("DELETE", order, $"/proposals/{first}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Guid second = Guid.CreateVersion7();
        await AmendAsync(order, second, new AddedProduct(await ProductAsync(), 1m, order.Lines[0].Id.Value));
        (await PackerAsync("DELETE", order, $"/proposals/{first}"))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent, "a late repeat of the first withdrawal");

        (await ShowAsync(order)).Proposal.ShouldNotBeNull().ProposalId.ShouldBe(second);
        (await ReadAsync(order)).OpenProposal.ShouldNotBeNull().Id.Value.ShouldBe(second);
    }

    // The order's row is not written by a decline, so its version alone would let both of these through.
    [Fact]
    public async Task Two_writers_that_both_read_the_proposal_open_cannot_both_close_it()
    {
        (Order order, Guid proposal) = await SeedProposedAsync();
        ProposalId id = new(proposal);
        await using AsyncServiceScope one = fixture.Factory.Services.CreateAsyncScope();
        await using AsyncServiceScope other = fixture.Factory.Services.CreateAsyncScope();
        Order answered = await LoadAsync(one, order);
        Order expired = await LoadAsync(other, order);

        answered.DeclineProposal(id, DateTimeOffset.UtcNow);
        answered.ClearDomainEvents();
        await SaveAsync(one);
        expired.ExpireProposal(id, DateTimeOffset.UtcNow);
        expired.ClearDomainEvents();

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => SaveAsync(other));
        (await ReadAsync(order)).Proposals.ShouldHaveSingleItem().State.ShouldBe(ProposalState.Declined);
    }

    // Three loaves at 2.50 for a customer who said nothing at checkout, which is to be asked.
    private async Task<Order> SeedAsync(Action<Order>? change = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Order order = Order.Place(
            new CustomerId(Buyer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Placed,
            SubstitutionPolicy.Ask);
        order.ConfirmStock(Placed, new Dictionary<ProductId, LocationId> { [order.Lines[0].ProductId] = Shelf });
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Placed);
        change?.Invoke(order);
        order.ClearDomainEvents();
        scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.Add(order);
        await SaveAsync(scope);

        return order;
    }

    private async Task<(Order Order, Guid Proposal)> SeedProposedAsync(DateTimeOffset? proposedAt = null)
    {
        Guid proposal = Guid.CreateVersion7();
        Order order = await SeedAsync(o => o.Propose(
            proposal,
            [],
            proposedAt ?? DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(5),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.40m, "EUR"), o.Lines[0].Id)]));

        return (order, proposal);
    }

    // Wheat bread at 2.40, which an order could be placed for.
    private async Task<Guid> ProductAsync()
    {
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.Products (ProductId, Name, NamedAt) VALUES ({0}, 'Wheat bread', {1})",
            product,
            Placed);
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt) " +
            "VALUES ({0}, 'EUR', 2.40, 1, {1})",
            product,
            Placed);

        return product;
    }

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

    private static async Task RefusedAsync(HttpResponseMessage response, string code)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement problem =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe(code);
    }

    private Task<HttpResponseMessage> AnswerAsync(
        Order order,
        Guid proposal,
        string answer,
        Guid? caller,
        string permissions = OrderingPermissions.Write) =>
        SendAsync("POST", $"/v1/orders/{order.Id.Value}/proposals/{proposal}/{answer}", caller, permissions);

    private Task<HttpResponseMessage> AmendAsync(Order order, Guid amendment, AddedProduct added) =>
        PackerAsync("POST", order, "/amendments", new AmendOrderRequest(amendment, [], [added]));

    private Task<HttpResponseMessage> PackerAsync(string method, Order order, string path, object? body = null) =>
        SendAsync(method, $"/v1/packing/orders/{order.Id.Value}{path}", Packer, OrderingPermissions.Fulfil, body);

    private async Task<PackingOrder> ShowAsync(Order order) =>
        (await (await PackerAsync("GET", order, string.Empty))
            .Content.ReadFromJsonAsync<PackingOrder>(TestContext.Current.CancellationToken))!;

    private async Task<CursorPage<PackingQueueOrder>> QueueAsync() =>
        (await (await SendAsync("GET", "/v1/packing/orders", Packer, OrderingPermissions.Fulfil))
            .Content.ReadFromJsonAsync<CursorPage<PackingQueueOrder>>(TestContext.Current.CancellationToken))!;

    private async Task<HttpResponseMessage> SendAsync(
        string method,
        string path,
        Guid? caller,
        string permissions,
        object? body = null)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = new(new HttpMethod(method), path);
        if (caller is { } id)
        {
            request.Headers.Add(TestAuthHandler.UserHeader, id.ToString());
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        }

        if (body is not null)
            request.Content = JsonContent.Create(body);

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
