using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Common.Infrastructure.Outbox;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Application.Orders.Packing.GetPackingQueue;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
// Aliased because Common.Application has a DependencyInjection too.
using MessagingRegistration = Ordering.Infrastructure.Messaging.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>ADR-379's supplement over a real broker: what an acceptance asks of Payments, and what each verdict and
/// the timer make of it.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderSupplementTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string PaymentsQueue = "payments-commands";

    /// <summary>How long a delivery is given to settle, generous for a loaded runner.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private static readonly Guid Buyer = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly Guid Packer = Guid.Parse("66666666-0000-0000-0000-000000000001");

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_customers_yes_asks_payments_for_the_rest_and_its_verdict_applies_the_amendment()
    {
        (Order order, Guid proposal) = await SeedAsync();
        int asked = await QueuedAsync();

        (await AcceptAsync(order, proposal)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await fixture.ProcessOutboxBatchAsync();

        await UntilAsync(async () => await QueuedAsync() == asked + 1, "the supplement was not asked for");
        PackingOrder waiting = await ShowAsync(order);
        PackingProposal shown = waiting.Proposal.ShouldNotBeNull();
        shown.State.ShouldBe("awaiting_payment");
        shown.SupplementAmount.ShouldBe(5m);
        shown.PaymentExpiresAt.ShouldNotBeNull();
        (await QueueAsync()).ShouldHaveSingleItem().ProposalOpen.ShouldBeTrue("the order still stands still");

        await PublishAsync(
            order,
            new SupplementaryPaymentAuthorised
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order.Id.Value,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order.Id.Value,
                Sequence = 1,
                Reference = "pay-2",
                Amount = 5m,
                Currency = "EUR",
                OnDelivery = false
            });

        Order paid = await EndedAsync(order);
        paid.Proposals.ShouldHaveSingleItem().State.ShouldBe(ProposalState.Accepted);
        (paid.Revision, paid.Total.Amount, paid.HeldAmount!.Value.Amount).ShouldBe((1, 12.50m, 12.50m));
        (await PublishedAsync()).ShouldBe(["OrderAmendmentAccepted", "OrderAmended"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_supplement_payments_declines_closes_the_proposal_unpaid()
    {
        (Order order, Guid proposal) = await SeedAsync();
        await AcceptAsync(order, proposal);

        await PublishAsync(
            order,
            new SupplementaryPaymentDeclined
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order.Id.Value,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order.Id.Value,
                Sequence = 1,
                Reason = "declined"
            });

        Order closed = await EndedAsync(order);
        closed.Proposals.ShouldHaveSingleItem().State.ShouldBe(ProposalState.Unpaid);
        (closed.Revision, closed.Total.Amount).ShouldBe((0, 7.50m));
    }

    [Fact]
    public async Task One_nobody_pays_for_is_closed_by_the_timer_its_acceptance_armed()
    {
        (Order order, Guid proposal) = await SeedAsync(accepted: true);

        // As the acceptance stages it, but for the wait, short enough to watch run out.
        await fixture.StageOutboxAsync(
            OutboxMessage.Stage(
                new OrderAmendmentAcceptedDomainEvent(
                    order.Id,
                    new ProposalId(proposal),
                    Money.Of(12.50m, "EUR"),
                    DateTimeOffset.UtcNow,
                    new Supplement(1, Money.Of(5m, "EUR"), DateTimeOffset.UtcNow.AddSeconds(2))),
                OutboxLane.Local,
                order.Id.Value,
                fixture.MessageTypes,
                fixture.OutboxJson));
        await fixture.ProcessOutboxBatchAsync();

        (await EndedAsync(order)).Proposals.ShouldHaveSingleItem().State.ShouldBe(ProposalState.Unpaid);
    }

    [Fact]
    public async Task An_order_lowered_after_its_capture_holds_only_what_is_left_of_it()
    {
        (Order order, Guid proposal) = await SeedAsync();
        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            Order lowered = (await scope.ServiceProvider
                .GetRequiredService<IOrderRepository>()
                .GetAsync(order.Id, TestContext.Current.CancellationToken))!;
            lowered.WithdrawProposal(new ProposalId(proposal), DateTimeOffset.UtcNow);
            lowered.Amend(Guid.CreateVersion7(), [(lowered.Lines[0].Id, 1m)], DateTimeOffset.UtcNow);
            lowered.ClearDomainEvents();
            await scope.ServiceProvider
                .GetRequiredService<OrderingDbContext>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await PublishAsync(order, Captured(order, 7.50m, sequence: null));

        await UntilAsync(
            async () => (await ReadAsync(order)).HeldAmount!.Value.Amount == 2.50m,
            $"the amount held was not lowered; {MessagingRegistration.CapturesQueue} heard nothing");
        (await ShowAsync(order)).HeldAmount.ShouldBe(2.50m, "the packer's screen judges an amendment by it");
    }

    [Fact]
    public async Task What_a_capture_kept_is_stored_and_lowers_the_amount_held_once_a_supplement_ends_unpaid()
    {
        (Order order, _) = await SeedAsync(accepted: true, held: 10m);
        await PublishAsync(order, Captured(order, 7.50m, sequence: null));
        await UntilAsync(
            async () => await StoredKeptAsync(order) == 7.50m,
            $"what was kept was not stored; {MessagingRegistration.CapturesQueue} heard nothing");
        (await ReadAsync(order)).HeldAmount!.Value.Amount.ShouldBe(10m, "the supplement was computed from it");

        await PublishAsync(
            order,
            new SupplementaryPaymentDeclined
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order.Id.Value,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order.Id.Value,
                Sequence = 1,
                Reason = "declined"
            });

        (await EndedAsync(order)).HeldAmount!.Value.Amount.ShouldBe(7.50m);
    }

    // Three loaves at 2.50, so 7.50 is held unless a test says more, and five of them proposed.
    private async Task<(Order Order, Guid Proposal)> SeedAsync(bool accepted = false, decimal? held = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid proposal = Guid.CreateVersion7();

        Order order = Order.Place(
            new CustomerId(Buyer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            now,
            SubstitutionPolicy.Ask);
        order.ConfirmStock(now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), now, held);
        order.Propose(
            proposal,
            [(order.Lines[0].Id, 5m)],
            now,
            TimeSpan.FromMinutes(5),
            mayExceedHeld: true);
        if (accepted)
            order.AcceptProposal(new ProposalId(proposal), now, TimeSpan.FromMinutes(5));
        order.ClearDomainEvents();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return (order, proposal);
    }

    private Task<HttpResponseMessage> AcceptAsync(Order order, Guid proposal) =>
        SendAsync(
            HttpMethod.Post,
            $"/v1/orders/{order.Id.Value}/proposals/{proposal}/accept",
            Buyer,
            OrderingPermissions.Write);

    private async Task<PackingOrder> ShowAsync(Order order) =>
        (await (await SendAsync(
                HttpMethod.Get,
                $"/v1/packing/orders/{order.Id.Value}",
                Packer,
                OrderingPermissions.Fulfil))
            .Content.ReadFromJsonAsync<PackingOrder>(TestContext.Current.CancellationToken))!;

    private async Task<IReadOnlyList<PackingQueueOrder>> QueueAsync() =>
        (await (await SendAsync(HttpMethod.Get, "/v1/packing/orders", Packer, OrderingPermissions.Fulfil))
            .Content.ReadFromJsonAsync<CursorPage<PackingQueueOrder>>(TestContext.Current.CancellationToken))!.Items;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Guid caller, string permissions)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = new(method, path);
        request.Headers.Add(TestAuthHandler.UserHeader, caller.ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static PaymentCaptured Captured(Order order, decimal amount, int? sequence) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = order.Id.Value,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = order.Id.Value,
        Reference = $"pay-{(sequence ?? 0) + 1}",
        Amount = amount,
        Currency = "EUR",
        Sequence = sequence
    };

    private async Task<decimal?> StoredKeptAsync(Order order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Order stored = (await db.Orders.FindAsync([order.Id], TestContext.Current.CancellationToken))!;

        return db.Entry(stored).Property<decimal?>("_paymentKept").CurrentValue;
    }

    /// <summary>Publishes as Payments would, to the type's exchange.</summary>
    private Task PublishAsync<T>(Order order, T verdict)
        where T : class =>
        fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(verdict, c => c.CorrelationId = order.Id.Value, TestContext.Current.CancellationToken);

    /// <summary>What waits for Payments, whose queue no test host reads; none before anything was sent.</summary>
    private Task<int> QueuedAsync() => fixture.QueueDepthAsync(PaymentsQueue);

    /// <summary>The contracts staged for the broker, by their types' names.</summary>
    private async Task<string[]> PublishedAsync() =>
    [
        .. (await fixture.OutboxAsync())
            .Where(r => r.Lane == OutboxLane.Broker)
            .Select(r => r.MessageType.Split('.')[^1].Split(',')[0])
    ];

    private async Task<Order> EndedAsync(Order order)
    {
        Order? held = null;
        await UntilAsync(
            async () => (held = await ReadAsync(order)).PendingProposal is null,
            $"the proposal was not ended; {MessagingRegistration.SupplementsQueue} heard nothing");

        return held!;
    }

    private async Task<Order> ReadAsync(Order order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(order.Id, TestContext.Current.CancellationToken))!;
    }

    private static async Task UntilAsync(Func<Task<bool>> done, string what)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Budget;
        while (!await done())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"Within {Budget}, {what}.");

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }
    }
}
