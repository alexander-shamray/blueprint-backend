using System.Diagnostics.Metrics;
using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Receipts.Application.Orders.RecordOrderPacked;
using Receipts.Application.Orders.RecordPaymentCaptured;
using Receipts.Infrastructure.Fiscal;
using Receipts.Infrastructure.Observability;
using Receipts.TestSupport;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>The gauge <c>ReceiptOverdue</c> reads (§13.6), over the real table.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OverdueReceiptTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly Guid _order = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_receipt_pending_past_the_age_is_counted_until_it_is_issued()
    {
        await DueAsync();
        IReceiptStats stats = fixture.Factory.Services.GetRequiredService<IReceiptStats>();
        TimeSpan age = fixture.Factory.Services.GetRequiredService<IOptions<FiscalOptions>>().Value.OverdueAge;
        await AgeAsync(age - TimeSpan.FromMinutes(5));
        Read(stats).ShouldBe([0], "it is not late yet, and nothing late is a zero and not an absence");

        await AgeAsync(age + TimeSpan.FromMinutes(5));
        Read(stats).ShouldBe([1]);

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        Read(stats).ShouldBe([0]);
    }

    [Fact]
    public void A_table_that_cannot_be_read_reports_nothing_and_not_a_zero()
    {
        Read(new Unreadable()).ShouldBeEmpty();
    }

    private static List<int> Read(IReceiptStats stats)
    {
        // The provider has to outlive the collection: a Meter disposed with its factory publishes nothing.
        using ServiceProvider provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = provider.GetRequiredService<IMeterFactory>();
        _ = new ReceiptMetrics(factory, stats, NullLogger<ReceiptMetrics>.Instance);

        // The same Meter the constructor used, since IMeterFactory caches by name.
        Meter mine = factory.Create(FiscalMetrics.MeterName);
        bool found = false;
        List<int> measured = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (!ReferenceEquals(instrument.Meter, mine) || instrument.Name != "receipts.overdue")
                return;

            found = true;
            l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => measured.Add(value));
        listener.Start();
        listener.RecordObservableInstruments();

        found.ShouldBeTrue("an empty reading would otherwise be of no gauge at all");
        return measured;
    }

    private async Task DueAsync()
    {
        await SendAsync(new RecordOrderPackedCommand(_order, FiscalSamples.Content("Apples"), FiscalSamples.At));
        await SendAsync(
            new RecordPaymentCapturedCommand(_order, FiscalSamples.Payment, 90m, "EUR", FiscalSamples.At));
    }

    private Task AgeAsync(TimeSpan age) =>
        fixture.ExecuteAsync(
            "UPDATE receipts.Receipts SET DueAt = DATEADD(second, -{0}, SYSDATETIMEOFFSET())",
            (int)age.TotalSeconds);

    private async Task SendAsync(ICommand<Result> command)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        (await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(command, TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
    }

    private sealed class Unreadable : IReceiptStats
    {
        public int OverdueCount() => throw new InvalidOperationException("The database is down.");
    }
}
