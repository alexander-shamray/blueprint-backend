using System.Globalization;
using Common.Application;
using Common.Contracts.Payments.V1;
using Ordering.Application.Orders.RecordCapture;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-410: every capture, a supplement's too, is recorded on its order with what was kept of it.</summary>
public class PaymentCapturedHandlerTests
{
    [Theory]
    [InlineData(null, null, 0, "7.50")]
    [InlineData(1, null, 1, "7.50")]
    [InlineData(null, "2.50", 0, "5.00")]
    public async Task A_capture_is_recorded_on_its_order_with_its_payment_and_what_was_kept(
        int? sequence,
        string? returning,
        int recorded,
        string kept)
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
                Sequence = sequence,
                Returning = returning is null ? null : decimal.Parse(returning, CultureInfo.InvariantCulture)
            },
            TestContext.Current.CancellationToken);

        dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordCaptureCommand(order, recorded, decimal.Parse(kept, CultureInfo.InvariantCulture)));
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
