using Common.Application;
using Ordering.Application.RegularPurchases.RefreshRegularPurchases;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;

namespace Ordering.Infrastructure.Projections;

/// <summary>Has a customer's profile derived again when what they bought has moved (ADR-353).</summary>
/// <remarks>The event says only which order: the orders themselves are read, so the lane's order and a redelivery
/// change nothing (§9.4). Public, because §6.2's scan is public-only.</remarks>
public sealed class RegularPurchaseProjection(IDispatcher dispatcher)
    : IProjectionHandler<OrderConfirmedDomainEvent>,
      IProjectionHandler<OrderAmendedDomainEvent>,
      IProjectionHandler<OrderCancelledDomainEvent>
{
    public Task HandleAsync(OrderConfirmedDomainEvent domainEvent, CancellationToken ct) =>
        RefreshAsync(domainEvent.OrderId, ct);

    public Task HandleAsync(OrderAmendedDomainEvent domainEvent, CancellationToken ct) =>
        RefreshAsync(domainEvent.OrderId, ct);

    public Task HandleAsync(OrderCancelledDomainEvent domainEvent, CancellationToken ct) =>
        RefreshAsync(domainEvent.OrderId, ct);

    private async Task RefreshAsync(OrderId order, CancellationToken ct)
    {
        Result refreshed = await dispatcher.SendAsync(new RefreshRegularPurchasesCommand(order.Value), ct);

        // Thrown with its code, so the outbox row keeps the cause and is tried again (§9.4).
        if (refreshed.IsFailure)
            throw new InvalidOperationException($"The regular purchases were not derived: {refreshed.Error.Code}.");
    }
}
