// Removed with: Ordering
using Common.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Web.Bff.Persistence;
using Xunit;
using MessagingRegistration = Web.Bff.Messaging.DependencyInjection;

namespace Web.Bff.Tests;

// The projection's rows, and its queue as the one an event goes to unless a test names another.
public sealed partial class BffServiceFixture
{
    /// <summary><see cref="DeliverAsync{T}(T, string)"/> to the projection's events queue.</summary>
    public Task DeliverAsync<T>(T message)
        where T : class, IIntegrationEvent =>
        DeliverAsync(message, MessagingRegistration.EventsQueue);

    /// <summary><see cref="SendAsync{T}(T, string)"/> to the projection's events queue.</summary>
    public Task SendAsync<T>(T message)
        where T : class, IIntegrationEvent =>
        SendAsync(message, MessagingRegistration.EventsQueue);

    /// <summary>One order's row, untracked, or null.</summary>
    public async Task<ProjectedOrder?> OrderAsync(Guid orderId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        BffDbContext db = scope.ServiceProvider.GetRequiredService<BffDbContext>();

        return await db.Database
            .SqlQuery<ProjectedOrder>(
                $"""
                SELECT OrderId, CustomerId, Currency, TotalAmount, Breakdown, AuthorisationAmount, Revision, PlacedAt,
                    ConfirmedAt, PackedAt, DispatchedAt, DeliveredAt, CancelledAt, CancelOutcome, AuthorisedAt,
                    AuthorisedAmount, RefundedAt, RefundedAmount, PaymentCurrency, TrackingNumber,
                    PaymentActionKind, PaymentActionExpiresAt, PaymentActionAttempt, CapturedAt, CapturedAmount,
                    ReceiptIssuedAt, PriceHeldUntil, PricedAttempt, Repricing, FirstSeenAt, AsOf
                FROM bff.Orders
                WHERE OrderId = {orderId}
                """)
            .SingleOrDefaultAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>One order's lines, in their numbered order.</summary>
    public async Task<IReadOnlyList<ProjectedLine>> LinesAsync(Guid orderId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        BffDbContext db = scope.ServiceProvider.GetRequiredService<BffDbContext>();

        return await db.Database
            .SqlQuery<ProjectedLine>(
                $"""
                SELECT LineNumber, LineId, ProductId, Unit, OrderedQuantity, Quantity, UnitPrice, DiscountAmount,
                    TaxAmount, TaxRate
                FROM bff.OrderLines
                WHERE OrderId = {orderId}
                """)
            .OrderBy(l => l.LineNumber)
            .ToListAsync(TestContext.Current.CancellationToken);
    }
}
