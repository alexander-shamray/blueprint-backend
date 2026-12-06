using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using Ordering.Application.Orders.FlagOrderForReview;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-258: a refund refused for good becomes the review command, under its own reason.</summary>
public class PaymentRefundFailedHandlerTests
{
    [Fact]
    public async Task A_failed_refund_flags_its_order_for_review_as_refund_failed()
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();

        await new PaymentRefundFailedHandler(dispatcher).HandleAsync(
            new PaymentRefundFailed
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero),
                OrderId = order,
                RefundId = Guid.CreateVersion7(),
                Reason = "refund_window_closed"
            },
            TestContext.Current.CancellationToken);

        // The provider's reason and the refund's id stay with Payments' read; the review's reason is Ordering's.
        dispatcher.Sent
            .ShouldHaveSingleItem()
            .ShouldBe(new FlagOrderForReviewCommand(order, ReviewReasons.RefundFailed));
        ReviewReasons.RefundFailed.ShouldBe("refund_failed");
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
