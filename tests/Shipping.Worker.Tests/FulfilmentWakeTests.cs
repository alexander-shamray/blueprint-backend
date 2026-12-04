using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Shipping.Application.Carrier;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Carrier;
using Shipping.Infrastructure.Fulfilment;
using Shipping.Infrastructure.Persistence;
using Shipping.TestSupport;
using Shouldly;
using WireMock.Server;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>The fulfilment loop under ADR-233: a commit that leaves it a row starts a pass with no tick, and a pass
/// that claimed is the tick's whole allowance of the carrier.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FulfilmentWakeTests : IAsyncLifetime
{
    /// <summary>How long nothing must happen for, where a pass that should not start would start at once.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);

    /// <summary>How far behind the engine's clock a row is stamped, so it is due at its commit.</summary>
    private static readonly TimeSpan Behind = TimeSpan.FromSeconds(1);

    /// <summary>The carrier calls one failing row costs: the pipeline's attempts inside the one booking.</summary>
    private const int CallsPerFailedRow = CarrierHop.MaxRetryAttempts + 1;

    private readonly ServiceFixture _fixture;
    private readonly FulfilmentSteps _steps;
    private readonly WireMockServer _carrier = ServiceFixture.StartCarrier();
    private readonly ShippingWorkerFactory _host;

    public FulfilmentWakeTests(ServiceFixture fixture)
    {
        _fixture = fixture;
        _steps = new FulfilmentSteps(fixture);

        // A host of its own for the carrier's faults, as the breaker they fill opens.
        _host = fixture.NewWorkerHost(_carrier.Urls[0] + "/");
    }

    public async ValueTask InitializeAsync()
    {
        await _fixture.ResetAsync();

        // Whatever an earlier test's commit left standing is not this test's.
        Signal.Take();
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _host.Dispose();
        }
        finally
        {
            _carrier.Stop();
        }

        return ValueTask.CompletedTask;
    }

    // The consuming host's, since its context is the one a consumed order commits on.
    private FulfilmentSignal Signal => _fixture.Factory.Services.GetRequiredService<FulfilmentSignal>();

    // The host's own container but for the clock, so the signal it waits on is the one the host's context raises;
    // the fixture's worker is never started, so this is the only loop.
    private FulfilmentWorker WorkerOn(HeldClock clock) =>
        ActivatorUtilities.CreateInstance<FulfilmentWorker>(_fixture.Factory.Services, clock);

    // The faulting host's carrier and breaker, woken by the consuming host's commits.
    private FulfilmentWorker FaultingWorkerOn(HeldClock clock) =>
        ActivatorUtilities.CreateInstance<FulfilmentWorker>(_host.Services, clock, Signal);

    /// <summary>Commits a shipment on the host's context, as the consumer's command does, stamped behind the
    /// engine's clock: the claim reads that clock, and it can lag the host's that stamps a consumed order by more
    /// than the commit takes, where the pass the commit wakes finds the row not yet due (ADR-233).</summary>
    private async Task<Guid> RecordAsync(string postalCode)
    {
        Guid order = Guid.CreateVersion7();
        _fixture.Ordering.Addresses[order] =
            FulfilmentSteps.Stub(new DeliveryAddress("1 Abay Avenue", null, "Almaty", postalCode, "KZ"));

        DateTimeOffset due = await _steps.DatabaseNowAsync() - Behind;

        await using AsyncServiceScope scope = _fixture.Factory.Services.CreateAsyncScope();
        ShippingDbContext db = scope.ServiceProvider.GetRequiredService<ShippingDbContext>();
        db.Shipments.Add(Shipment.For(ShipmentId.New(), new OrderId(order), due));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return order;
    }

    private Task BecomesAsync(Guid order, string status) =>
        FulfilmentSteps.WaitUntil(async () => await _steps.StatusAsync(order) == status);

    /// <summary>Waits until a pass has taken the request standing, which says one has begun since the raise; what
    /// started it is the caller's to settle.</summary>
    private Task TakenAsync() => FulfilmentSteps.WaitUntil(() => Task.FromResult(!Signal.Raised.IsCompleted));

    /// <summary>Fires the one tick that a closed wake leaves as a pass's only start, waits until that pass has
    /// taken a request left standing, and then gives its claim a round trip.</summary>
    private async Task TickAPassAsync(HeldClock clock)
    {
        Signal.Raise();
        clock.Tick();

        await TakenAsync();
        await _steps.DatabaseNowAsync();
    }

    [Fact]
    public async Task A_confirmed_order_is_booked_with_the_timer_never_ticking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using FulfilmentWorker worker = WorkerOn(new HeldClock());
        await worker.StartAsync(ct);

        try
        {
            Guid order = await RecordAsync("SIM-TRANSIT");

            await BecomesAsync(order, "Booked");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_cancellation_of_a_booked_shipment_reaches_the_carrier_with_the_timer_never_ticking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Shipment booked = await _fixture.BookedAsync("SIM-TRANSIT");
        using FulfilmentWorker worker = WorkerOn(new HeldClock());
        await worker.StartAsync(ct);

        try
        {
            await _steps.PublishAsync(FulfilmentSteps.Cancelled(booked.OrderId.Value));

            await BecomesAsync(booked.OrderId.Value, "Voided");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_commit_after_an_empty_pass_is_booked_without_a_tick()
    {
        // A pass that claims nothing must leave the wake open, as an idle worker's every tick is such a pass. The
        // clock is never ticked, so no pass here is a tick's.
        CancellationToken ct = TestContext.Current.CancellationToken;
        using FulfilmentWorker worker = WorkerOn(new HeldClock());
        await worker.StartAsync(ct);

        try
        {
            Signal.Raise();
            await TakenAsync();

            // Taken only by the loop back at its wait, so the first pass has ended and left the wake open.
            Signal.Raise();
            await TakenAsync();
            (await _fixture.ShipmentCountAsync()).ShouldBe(0);

            Guid order = await RecordAsync("SIM-TRANSIT");

            await BecomesAsync(order, "Booked");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task An_order_confirmed_after_a_wake_booked_one_waits_for_the_tick()
    {
        // A batch a tick is the pace the carrier is pressed at (ADR-157), and the wake must not raise it.
        CancellationToken ct = TestContext.Current.CancellationToken;
        HeldClock clock = new();
        using FulfilmentWorker worker = WorkerOn(clock);
        await worker.StartAsync(ct);

        try
        {
            Guid first = await RecordAsync("SIM-TRANSIT");
            await BecomesAsync(first, "Booked");

            Guid second = await RecordAsync("SIM-TRANSIT");
            await Task.Delay(Quiet, ct);

            (await _steps.StatusAsync(second)).ShouldBe("Pending");

            clock.Tick();

            await BecomesAsync(second, "Booked");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_carrier_that_is_down_is_asked_once_a_tick_however_many_orders_wake_the_worker()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        HeldClock clock = new();
        using FulfilmentWorker worker = FaultingWorkerOn(clock);
        await worker.StartAsync(ct);

        try
        {
            Guid first = await RecordAsync("SIM-DOWN");
            await FulfilmentSteps.WaitUntil(async () => await _steps.AttemptsAsync(first) == 1);
            FulfilmentSteps.BookingCalls(_carrier).ShouldBe(CallsPerFailedRow);

            // Two more rows due at once, each commit a wake, and the wake raised again for good measure.
            Guid second = await RecordAsync("SIM-DOWN");
            Guid third = await RecordAsync("SIM-DOWN");
            Signal.Raise();
            await Task.Delay(Quiet, ct);

            FulfilmentSteps.BookingCalls(_carrier).ShouldBe(
                CallsPerFailedRow,
                "the failed pass closed the wake, so no order placed since reaches the carrier before the tick");

            clock.Tick();
            await FulfilmentSteps.WaitUntil(async () =>
                await _steps.AttemptsAsync(second) + await _steps.AttemptsAsync(third) == 1);
            Signal.Raise();
            await Task.Delay(Quiet, ct);

            FulfilmentSteps.BookingCalls(_carrier).ShouldBe(
                2 * CallsPerFailedRow,
                "the tick is one batch, and the wake it reopened closed again on that batch's failure");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_row_backing_off_is_not_claimed_however_often_the_worker_is_woken()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = await RecordAsync("SIM-DOWN");

        // At the ladder's cap, so the wait outlasts the test and no pass below may find the row due.
        int attemptsBefore = OutboxDispatcher.BackoffAttemptCap;
        await _fixture.SetAttemptsAsync(new ShipmentId(await _steps.ShipmentIdAsync(order)), attemptsBefore);

        HeldClock clock = new();
        using FulfilmentWorker worker = FaultingWorkerOn(clock);
        await worker.StartAsync(ct);

        try
        {
            await FulfilmentSteps.WaitUntil(async () => await _steps.AttemptsAsync(order) == attemptsBefore + 1);

            // The tick's pass claims nothing, which reopens the wake; every pass after it is a wake's.
            await TickAPassAsync(clock);

            for (int wake = 0; wake < 5; wake++)
            {
                Signal.Raise();
                await TakenAsync();
                await _steps.DatabaseNowAsync();
            }

            (await _steps.AttemptsAsync(order)).ShouldBe(attemptsBefore + 1);
            FulfilmentSteps.BookingCalls(_carrier).ShouldBe(CallsPerFailedRow);
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }
}
