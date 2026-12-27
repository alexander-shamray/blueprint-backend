using System.Diagnostics.Metrics;
using Common.Application;
using Common.Contracts.Shipping.V1;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Orders.RecordOrderDispatched;
using Payments.Application.Refunds.AskSavedRefund;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-261: what both capture triggers send, and what is counted once its unit has committed.</summary>
public sealed class CapturePaymentHandlerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly Guid _order = Guid.CreateVersion7();
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly List<(long Value, string Channel, string Outcome)> _counted = [];
    private readonly MeterListener _listener = new();
    private readonly CaptureMetrics _metrics;

    public CapturePaymentHandlerTests()
    {
        IMeterFactory factory = _services.GetRequiredService<IMeterFactory>();
        _metrics = new CaptureMetrics(factory);
        Meter mine = factory.Create(CaptureMetrics.MeterName);

        _listener.InstrumentPublished = (instrument, l) =>
        {
            // This test's meter, never one matched by name, since a MeterListener is process-wide.
            if (ReferenceEquals(instrument.Meter, mine) && instrument.Name == "payments.captures")
                l.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            Dictionary<string, object?> read = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            _counted.Add((value, (string)read["channel"]!, (string)read["outcome"]!));
        });
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _services.Dispose();
    }

    private Task<Result> CaptureAsync(
        RecordingDispatcher dispatcher,
        decimal? amount = null,
        string? currency = null) =>
        new CapturePaymentHandler(dispatcher, _metrics).HandleAsync(
            new CapturePaymentCommand(_order, amount, currency),
            TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(CaptureOutcome.Captured)]
    [InlineData(CaptureOutcome.Declined)]
    [InlineData(CaptureOutcome.Voided)]
    public async Task What_a_capture_came_to_is_counted_once_under_its_channel(string outcome)
    {
        RecordingDispatcher dispatcher = new(Result.Success(new CaptureOutcome("second", outcome)));

        (await CaptureAsync(dispatcher, 40m, "EUR")).IsSuccess.ShouldBeTrue();

        dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new TakeCaptureCommand(
            PaymentIntentId.First(new OrderId(_order)),
            40m,
            "EUR"));
        _counted.ShouldBe([(1L, "second", outcome)]);
    }

    [Fact]
    public async Task A_trigger_that_changed_nothing_is_no_capture()
    {
        RecordingDispatcher dispatcher = new(Result.Success(new CaptureOutcome("second", CaptureOutcome.Unchanged)));

        (await CaptureAsync(dispatcher)).IsSuccess.ShouldBeTrue();

        _counted.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refusal_goes_back_to_the_bus_and_is_not_counted_here()
    {
        RecordingDispatcher dispatcher = new(Result.Failure<CaptureOutcome>(CaptureErrors.NoAuthorisation));

        (await CaptureAsync(dispatcher)).Error.ShouldBe(CaptureErrors.NoAuthorisation);

        _counted.ShouldBeEmpty("the consumer counts a command's refusal (§9.8)");
        dispatcher.Sent[^1].ShouldBeOfType<AskSavedRefundCommand>("a supplement's refund may still be saved");
    }

    [Fact]
    public async Task ShipmentDispatched_is_recorded_and_then_asks_for_the_orders_total()
    {
        RecordingDispatcher dispatcher = new(Result.Success());

        await new ShipmentDispatchedHandler(dispatcher, NullLogger<ShipmentDispatchedHandler>.Instance).HandleAsync(
            new ShipmentDispatched
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order,
                OccurredAt = Now,
                OrderId = _order,
                TrackingNumber = "TRK-1"
            },
            TestContext.Current.CancellationToken);

        dispatcher.Sent.ShouldBe(
        [
            new RecordOrderDispatchedCommand(_order, Now),
            new CapturePaymentCommand(_order, null, null)
        ]);
    }

    private sealed class RecordingDispatcher(Result answer) : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct)
        {
            Sent.Add(command);
            object result = command is AskSavedRefundCommand ? Result.Success<AskedRefund?>(null) : answer;
            return Task.FromResult((TResult)result);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
