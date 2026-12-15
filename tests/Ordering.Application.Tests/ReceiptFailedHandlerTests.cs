using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Receipts.V1;
using Ordering.Application.Orders.FlagOrderForReview;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-357: a receipt that will not be asked for again becomes the review command, under its own reason.
/// </summary>
public class ReceiptFailedHandlerTests
{
    [Theory]
    [InlineData(ReceiptKinds.Sale, ReceiptOutcomes.Refused)]
    [InlineData(ReceiptKinds.Refund, ReceiptOutcomes.Abandoned)]
    public async Task A_failed_receipt_flags_its_order_for_review_as_receipt_failed(string kind, string outcome)
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();

        await new ReceiptFailedHandler(dispatcher).HandleAsync(
            new ReceiptFailed
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero),
                OrderId = order,
                ReceiptId = Guid.CreateVersion7(),
                Kind = kind,
                Outcome = outcome
            },
            TestContext.Current.CancellationToken);

        // Which receipt it was, and why, stays with Receipts; the review's reason is Ordering's.
        dispatcher.Sent
            .ShouldHaveSingleItem()
            .ShouldBe(new FlagOrderForReviewCommand(order, ReviewReasons.ReceiptFailed));
        ReviewReasons.ReceiptFailed.ShouldBe("receipt_failed");
    }

    private sealed class RecordingDispatcher : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct)
        {
            Sent.Add(command);
            return Task.FromResult((TResult)(object)Result.Success());
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
