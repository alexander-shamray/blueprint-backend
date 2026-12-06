using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using Ordering.Application.Orders.FlagOrderForReview;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-257: a capture refused for good becomes the review command, under its own reason.</summary>
public class PaymentCaptureFailedHandlerTests
{
    [Fact]
    public async Task A_failed_capture_flags_its_order_for_review_as_capture_failed()
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();

        await new PaymentCaptureFailedHandler(dispatcher).HandleAsync(
            new PaymentCaptureFailed
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero),
                OrderId = order,
                Reason = "capture_expired"
            },
            TestContext.Current.CancellationToken);

        // The provider's reason stays with Payments' read; the review's reason is Ordering's own closed code.
        dispatcher.Sent
            .ShouldHaveSingleItem()
            .ShouldBe(new FlagOrderForReviewCommand(order, ReviewReasons.CaptureFailed));
        ReviewReasons.CaptureFailed.ShouldBe("capture_failed");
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
