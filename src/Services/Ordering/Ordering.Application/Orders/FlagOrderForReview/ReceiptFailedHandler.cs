using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Receipts.V1;

namespace Ordering.Application.Orders.FlagOrderForReview;

/// <summary>A fiscal receipt that will not be asked for again is for a person, since the order still owes it.</summary>
/// <remarks>
/// ADR-357, by ADR-258's precedent: read beside the saga, whose instance is most often gone and which the review's
/// handler does not read. One row an order, whichever of its receipts failed and how: Receipts' own rows say.
/// </remarks>
public sealed class ReceiptFailedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<ReceiptFailed>
{
    // The Result is dropped, as CommandConsumer drops one (§9.8); an order's second failed receipt is absorbed by the
    // review's own insert.
    public async Task HandleAsync(ReceiptFailed integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new FlagOrderForReviewCommand(integrationEvent.OrderId, ReviewReasons.ReceiptFailed),
            ct);
}
