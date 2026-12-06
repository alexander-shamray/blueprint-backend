using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.FlagOrderForReview;

/// <summary>A refund refused for good is for a person, since money owed to a customer is not back: a review row.</summary>
/// <remarks>
/// ADR-258, by ADR-241's precedent: read beside the saga, which ended long before a refund, and the review's
/// handler reads no instance. One row an order: Payments' read lists each refund that failed.
/// </remarks>
public sealed class PaymentRefundFailedHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<PaymentRefundFailed>
{
    public async Task HandleAsync(PaymentRefundFailed integrationEvent, CancellationToken ct)
    {
        // The Result is dropped, as CommandConsumer drops one (§9.8); a second failed refund of one order is
        // absorbed by the review's own insert.
        await dispatcher.SendAsync(
            new FlagOrderForReviewCommand(integrationEvent.OrderId, ReviewReasons.RefundFailed),
            ct);
    }
}
