using Common.Application;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Shipping.Application.Carrier;
using Shipping.Application.Orders.RecordOrderCancelled;
using Shipping.Application.Orders.RecordOrderConfirmed;
using Shipping.Application.Privacy.EndWaitingShipment;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Fulfilment;
using Shipping.Infrastructure.Persistence;
using Shipping.TestSupport;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>The fulfilment wake is raised by the commits that put a shipment in the worker's claim and by no
/// other (ADR-233), read on the host's own context because the commit is the provider's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FulfilmentCommitInterceptorTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly FulfilmentSteps _steps = new(fixture);

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();

        // Whatever an earlier test's commit left standing is not this test's.
        Signal.Take();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private FulfilmentSignal Signal => fixture.Factory.Services.GetRequiredService<FulfilmentSignal>();

    private bool Raised => Signal.Raised.IsCompleted;

    private async Task SendAsync(ICommand<Result> command)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result result = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(command, TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
    }

    private Task<Guid> ConfirmAsync() =>
        _steps.ConfirmAsync(new DeliveryAddress("1 Abay Avenue", null, "Almaty", "SIM-TRANSIT", "KZ"));

    /// <summary>Saves a pending shipment in a transaction of the test's own and hands it over still open.</summary>
    private async Task SavedAsync(Func<IDbContextTransaction, Task> then)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        ShippingDbContext db = scope.ServiceProvider.GetRequiredService<ShippingDbContext>();

        // Through the strategy, which refuses a transaction begun outside it (§6.3).
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);

            db.Shipments.Add(Shipment.For(ShipmentId.New(), new OrderId(Guid.CreateVersion7()), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);

            await then(tx);
        });
    }

    [Fact]
    public async Task A_recorded_shipment_raises_the_signal_at_its_commit_and_not_at_the_save_before_it()
    {
        bool raisedAtTheSave = true;

        await SavedAsync(async tx =>
        {
            // Saved and not yet committed: a pass woken here would claim nothing and take the request with it.
            raisedAtTheSave = Raised;

            await tx.CommitAsync(TestContext.Current.CancellationToken);
        });

        raisedAtTheSave.ShouldBeFalse();
        Raised.ShouldBeTrue();
    }

    [Fact]
    public async Task A_shipment_whose_transaction_rolls_back_raises_nothing()
    {
        await SavedAsync(tx => tx.RollbackAsync(TestContext.Current.CancellationToken));

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_shipment_whose_transaction_is_disposed_uncommitted_raises_nothing()
    {
        await SavedAsync(_ => Task.CompletedTask);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_confirmed_order_raises_the_signal_through_the_consumers_own_commit()
    {
        await ConfirmAsync();

        Raised.ShouldBeTrue();
    }

    [Fact]
    public async Task A_cancellation_asked_of_a_booked_shipment_raises_the_signal()
    {
        Shipment booked = await fixture.BookedAsync("SIM-TRANSIT");
        Signal.Take();

        await SendAsync(new VoidShipmentCommand(booked.OrderId.Value));

        Raised.ShouldBeTrue();
    }

    [Fact]
    public async Task A_cancellation_asked_a_second_time_raises_nothing()
    {
        Shipment booked = await fixture.BookedAsync("SIM-TRANSIT");
        await SendAsync(new VoidShipmentCommand(booked.OrderId.Value));
        Signal.Take();

        await SendAsync(new VoidShipmentCommand(booked.OrderId.Value));

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_tombstone_for_an_order_never_confirmed_raises_nothing()
    {
        // Added, and Voided in the same commit: a row the claim never selects.
        await SendAsync(new VoidShipmentCommand(Guid.CreateVersion7()));

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_shipment_found_already_recorded_raises_nothing()
    {
        Guid order = await ConfirmAsync();
        Signal.Take();

        await SendAsync(new CreateShipmentCommand(order));

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task Voiding_a_pending_shipment_raises_nothing()
    {
        Guid order = await ConfirmAsync();
        Signal.Take();

        await SendAsync(new VoidShipmentCommand(order));

        (await _steps.StatusAsync(order)).ShouldBe("Voided");
        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task Ending_a_pending_shipment_for_an_erasure_raises_nothing()
    {
        Guid order = await ConfirmAsync();
        Signal.Take();

        await SendAsync(new EndWaitingShipmentCommand(order));

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task The_workers_own_booking_and_the_trackers_page_raise_nothing()
    {
        Guid order = await ConfirmAsync();
        Signal.Take();

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        Raised.ShouldBeFalse();

        await fixture.WaitUntilPollDueAsync(order);
        (await fixture.RunTrackingPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Dispatched");
        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_failed_pass_backing_its_row_off_raises_nothing()
    {
        Guid order = await ConfirmAsync();
        Signal.Take();

        // The owner's refusal throws before the carrier is asked, and the backoff is raw SQL (ADR-052).
        fixture.Ordering.Fail(StatusCode.PermissionDenied);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0);

        (await _steps.AttemptsAsync(order)).ShouldBe(1);
        Raised.ShouldBeFalse();
    }
}
