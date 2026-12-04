using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Shipping.Application.Carrier;
using Shipping.Application.Orders.RecordOrderCancelled;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Persistence;
using Shipping.Infrastructure.Tracking;
using Shipping.TestSupport;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>The tracking loop under ADR-233: the commit that books a shipment starts its first poll with no tick,
/// no other commit does, and a pass that claimed is the tick's whole allowance of the carrier.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class TrackingWakeTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>How long nothing must happen for, where a pass that should not start would start at once.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);

    /// <summary>How far behind the engine's clock a booking is stamped, so its poll is due at its commit.</summary>
    private static readonly TimeSpan Behind = TimeSpan.FromSeconds(1);

    private readonly FulfilmentSteps _steps = new(fixture);

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();

        // Whatever an earlier test's commit left standing is not this test's.
        Signal.Take();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private TrackingSignal Signal => fixture.Factory.Services.GetRequiredService<TrackingSignal>();

    private bool Raised => Signal.Raised.IsCompleted;

    // The host's own container but for the clock, so the signal it waits on is the one the host's context raises;
    // the fixture's worker is never started, so this is the only loop.
    private TrackingWorker WorkerOn(HeldClock clock) =>
        ActivatorUtilities.CreateInstance<TrackingWorker>(fixture.Factory.Services, clock);

    private Task<Guid> ConfirmAsync(string postalCode) =>
        _steps.ConfirmAsync(new DeliveryAddress("1 Abay Avenue", null, "Almaty", postalCode, "KZ"));

    /// <summary>Books through one driven fulfilment pass, whose commit is the one under test.</summary>
    private async Task<Guid> BookAsync(string postalCode)
    {
        Guid order = await ConfirmAsync(postalCode);
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        return order;
    }

    /// <summary>Commits a booking on the host's context, as the fulfilment pass does, under the reference the
    /// simulator's feed answers to and stamped behind the engine's clock: the claim reads that clock, and it can lag
    /// the host's that stamps a pass's booking by more than the commit takes, where the pass the commit wakes finds
    /// the row not yet due (ADR-233).</summary>
    private async Task<Guid> BookDueAsync(string postalCode)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();
        DateTimeOffset due = await _steps.DatabaseNowAsync() - Behind;

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        ShippingDbContext db = scope.ServiceProvider.GetRequiredService<ShippingDbContext>();
        Shipment shipment = Shipment.For(ShipmentId.New(), new OrderId(order), due);
        db.Shipments.Add(shipment);
        await db.SaveChangesAsync(ct);

        shipment.Book($"crr_{postalCode}", $"TRK-{postalCode}", due).ShouldBeTrue();
        await db.SaveChangesAsync(ct);

        return order;
    }

    private Task BecomesAsync(Guid order, string status) =>
        FulfilmentSteps.WaitUntil(async () => await _steps.StatusAsync(order) == status);

    /// <summary>Waits until a pass has taken the request standing, which says one has begun since the raise; what
    /// started it is the caller's to settle.</summary>
    private Task TakenAsync() => FulfilmentSteps.WaitUntil(() => Task.FromResult(!Raised));

    private Task<int> PollAttemptsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = PollAttempts FROM shipping.Shipments WHERE OrderId = {0}", order);

    [Fact]
    public async Task The_commit_that_books_a_shipment_raises_the_signal_and_the_one_that_recorded_it_does_not()
    {
        Guid order = await ConfirmAsync("SIM-TRANSIT");

        Raised.ShouldBeFalse();

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        Raised.ShouldBeTrue();
    }

    [Fact]
    public async Task A_booking_the_carrier_refuses_raises_nothing()
    {
        Guid order = await BookAsync("SIM-REFUSED");

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_page_that_schedules_the_next_poll_raises_nothing()
    {
        Guid order = await BookAsync("SIM-TRANSIT");
        await fixture.WaitUntilPollDueAsync(order);
        Signal.Take();

        (await fixture.RunTrackingPassAsync()).ShouldBe(1);

        // Despatched and due again a poll interval on, which is the tick's to find.
        (await _steps.StatusAsync(order)).ShouldBe("Dispatched");
        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_poll_that_fails_and_backs_off_raises_nothing()
    {
        Guid order = await BookAsync("SIM-STRANGE");
        await fixture.WaitUntilPollDueAsync(order);
        Signal.Take();

        (await fixture.RunTrackingPassAsync()).ShouldBe(0);

        (await PollAttemptsAsync(order)).ShouldBe(1);
        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_cancellation_asked_of_a_booked_shipment_raises_nothing()
    {
        Guid order = await BookAsync("SIM-TRANSIT");
        Signal.Take();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<Common.Application.IDispatcher>()
            .SendAsync(new VoidShipmentCommand(order), TestContext.Current.CancellationToken);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_booked_shipment_is_polled_with_the_timer_never_ticking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TrackingWorker worker = WorkerOn(new HeldClock());
        await worker.StartAsync(ct);

        try
        {
            Guid order = await BookDueAsync("SIM-TRANSIT");

            await BecomesAsync(order, "Dispatched");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_booking_after_an_empty_pass_is_polled_without_a_tick()
    {
        // A pass that claims nothing must leave the wake open, as an idle worker's every tick is such a pass. The
        // clock is never ticked, so no pass here is a tick's.
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TrackingWorker worker = WorkerOn(new HeldClock());
        await worker.StartAsync(ct);

        try
        {
            Signal.Raise();
            await TakenAsync();

            // Taken only by the loop back at its wait, so the first pass has ended and left the wake open.
            Signal.Raise();
            await TakenAsync();
            (await fixture.ShipmentCountAsync()).ShouldBe(0);

            Guid order = await BookDueAsync("SIM-TRANSIT");

            await BecomesAsync(order, "Dispatched");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_shipment_booked_after_a_wake_polled_one_waits_for_the_tick()
    {
        // A batch a tick is the pace the carrier is pressed at (ADR-157), and the wake must not raise it.
        CancellationToken ct = TestContext.Current.CancellationToken;
        HeldClock clock = new();
        using TrackingWorker worker = WorkerOn(clock);
        await worker.StartAsync(ct);

        try
        {
            Guid first = await BookDueAsync("SIM-TRANSIT");
            await BecomesAsync(first, "Dispatched");

            Guid second = await BookDueAsync("SIM-TRANSIT");
            await Task.Delay(Quiet, ct);

            (await _steps.StatusAsync(second)).ShouldBe("Booked");

            clock.Tick();

            await BecomesAsync(second, "Dispatched");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_feed_that_fails_is_asked_once_a_tick_however_many_bookings_wake_the_worker()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        HeldClock clock = new();
        using TrackingWorker worker = WorkerOn(clock);
        await worker.StartAsync(ct);

        try
        {
            Guid first = await BookDueAsync("SIM-STRANGE");
            await FulfilmentSteps.WaitUntil(async () => await PollAttemptsAsync(first) == 1);

            Guid second = await BookDueAsync("SIM-STRANGE");
            Signal.Raise();
            await Task.Delay(Quiet, ct);

            (await PollAttemptsAsync(second)).ShouldBe(
                0,
                "the failed pass closed the wake, so no booking made since reaches the carrier before the tick");
            (await PollAttemptsAsync(first)).ShouldBe(1);

            clock.Tick();

            await FulfilmentSteps.WaitUntil(async () => await PollAttemptsAsync(second) == 1);
            (await PollAttemptsAsync(first)).ShouldBe(1, "the row backing off is not due, whatever starts the pass");
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }
}
