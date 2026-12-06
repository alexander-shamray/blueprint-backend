using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.FlagOrderForReview;

/// <summary>A capture refused for good is for a person, since a shipment is never recalled: a review row.</summary>
/// <remarks>
/// ADR-257, by ADR-241's precedent: read beside the saga, which finalised on the despatch and may be gone, and
/// the review's handler reads no instance.
/// </remarks>
public sealed class PaymentCaptureFailedHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<PaymentCaptureFailed>
{
    public async Task HandleAsync(PaymentCaptureFailed integrationEvent, CancellationToken ct)
    {
        // The Result is dropped, as CommandConsumer drops one (§9.8); a second report of one order is absorbed
        // by the review's own insert.
        await dispatcher.SendAsync(
            new FlagOrderForReviewCommand(integrationEvent.OrderId, ReviewReasons.CaptureFailed),
            ct);
    }
}
