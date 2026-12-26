using Common.Application;
using Common.Contracts.Payments.V1;
using Ordering.Application.Orders.RecordCapture;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-398: every capture, a supplement's too, is recorded on its order.</summary>
public class PaymentCapturedHandlerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task A_capture_is_recorded_on_its_order_whichever_payment_it_took(int? sequence)
    {
        RecordingDispatcher dispatcher = new();
        Guid order = Guid.CreateVersion7();

        await new PaymentCapturedHandler(dispatcher).HandleAsync(
            new PaymentCaptured
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero),
                OrderId = order,
                Reference = "pay-1",
                Amount = 7.50m,
                Currency = "EUR",
                Sequence = sequence
            },
            TestContext.Current.CancellationToken);

        dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new RecordCaptureCommand(order));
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
