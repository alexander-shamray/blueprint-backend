using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.FlagOrderForReview;

/// <summary>Money a provider reported for a cancelled order is for a person: a review row (ADR-241).</summary>
/// <remarks>
/// ADR-241: read beside the saga and not by it. The saga has compensated and may be gone, and the review's
/// handler reads no instance, so the row is written either way.
/// </remarks>
public sealed class PaymentReportedAfterCancellationHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<PaymentReportedAfterCancellation>
{
    public async Task HandleAsync(PaymentReportedAfterCancellation integrationEvent, CancellationToken ct)
    {
        // The Result is dropped, as CommandConsumer drops one (§9.8); a second report of one order is absorbed
        // by the review's own insert.
        await dispatcher.SendAsync(
            new FlagOrderForReviewCommand(integrationEvent.OrderId, ReviewReasons.PaymentAfterCancellation),
            ct);
    }
}
