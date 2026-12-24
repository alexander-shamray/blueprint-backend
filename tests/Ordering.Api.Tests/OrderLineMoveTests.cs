using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Api;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Ordering.Infrastructure.Messaging.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>ADR-381 over HTTP, the broker and the database: a packer moves a line, and Inventory's no puts it back.
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderLineMoveTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long a delivery is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private static readonly Guid Packer = Guid.Parse("77777777-0000-0000-0000-000000000001");

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_packer_moves_the_only_line_and_a_refusal_from_inventory_puts_it_back()
    {
        LocationId near = new(Guid.CreateVersion7());
        LocationId far = new(Guid.CreateVersion7());
        Order order = await SeedAsync(near);
        OrderLine line = order.Lines[0];

        (await PostAsync($"/v1/packing/orders/{order.Id.Value}/claim")).ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(
                $"/v1/packing/orders/{order.Id.Value}/amendments",
                new
                {
                    amendmentId = Guid.CreateVersion7(),
                    lines = new[] { new { lineId = line.Id.Value, quantity = 3m, locationId = far.Value } }
                }))
            .ShouldBe(HttpStatusCode.NoContent);

        Order moved = await ReadAsync(order);
        (moved.Lines[0].Location, moved.Revision).ShouldBe((far, 1));
        (await AmendedAsync()).ShouldBe(1);

        await fixture.Factory.Services.GetRequiredService<IBus>().Publish(
            new StockMoveFailed
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order.Id.Value,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order.Id.Value,
                Revision = 1,
                Lines = [new UnmovedLine(line.ProductId.Value, far.Value, near.Value)]
            },
            c => c.CorrelationId = order.Id.Value,
            TestContext.Current.CancellationToken);

        Order returned = await ReturnedAsync(order);
        returned.Lines[0].Location.ShouldBe(near);
        (await AmendedAsync()).ShouldBe(2, "whoever keeps the order's lines hears where it is again");
    }

    [Fact]
    public async Task A_proposal_keeps_the_move_it_carries_through_the_database()
    {
        LocationId near = new(Guid.CreateVersion7());
        LocationId far = new(Guid.CreateVersion7());
        Guid proposal = Guid.CreateVersion7();
        Order order = await SeedAsync(
            near,
            o => o.Propose(
                proposal,
                [(o.Lines[0].Id, 4m)],
                DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(5),
                mayExceedHeld: true,
                moves: [(o.Lines[0].Id, far)]));

        Order kept = await ReadAsync(order);

        kept.Lines[0].Location.ShouldBe(near);
        ProposedLine line = kept.Proposals.ShouldHaveSingleItem().Lines.ShouldHaveSingleItem();
        (line.Location, line.MovesTo).ShouldBe((near, far));
    }

    private async Task<Order> SeedAsync(LocationId at, Action<Order>? then = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            now,
            SubstitutionPolicy.Refuse);
        order.ConfirmStock(now, new Dictionary<ProductId, LocationId> { [order.Lines[0].ProductId] = at });
        order.ConfirmPayment(PaymentReference.Of("pay-1"), now);
        then?.Invoke(order);
        order.ClearDomainEvents();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return order;
    }

    private async Task<HttpStatusCode> PostAsync(string path, object? body = null)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, path);
        request.Headers.Add(TestAuthHandler.UserHeader, Packer.ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Fulfil);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    private async Task<int> AmendedAsync() =>
        (await fixture.OutboxAsync()).Count(r =>
            r.Lane == OutboxLane.Broker && r.MessageType.Contains("OrderAmended", StringComparison.Ordinal));

    private async Task<Order> ReadAsync(Order order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(order.Id, TestContext.Current.CancellationToken))!;
    }

    private async Task<Order> ReturnedAsync(Order order)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Budget;
        Order read;
        while ((read = await ReadAsync(order)).Revision < 2)
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"{MessagingRegistration.StockMovesQueue} heard nothing within {Budget}.");

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        return read;
    }
}
