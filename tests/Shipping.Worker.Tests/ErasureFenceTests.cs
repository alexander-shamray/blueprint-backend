using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Shipping.Application.Addresses;
using Shipping.Application.Carrier;
using Shipping.Application.Privacy;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Persistence;
using Shipping.TestSupport;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>An erasure in flight against a worker saving an address, on a real engine's locks.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ErasureFenceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DeliveryAddress Address = new("1 High Street", null, "Almaty", "050000", "KZ");

    private static readonly DateTimeOffset Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    public ValueTask InitializeAsync() => new(fixture.ResetAsync());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_address_saved_while_an_erasure_that_found_none_is_open_waits_for_its_commit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid subject = Guid.CreateVersion7();
        OrderId order = new(Guid.CreateVersion7());
        TaskCompletionSource deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource commit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The erasure's DELETE matches nothing, as when the worker has not saved yet; the unit stays open after it.
        await using AsyncServiceScope erasing = fixture.Factory.Services.CreateAsyncScope();
        Task erasure = erasing.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            async inner =>
            {
                int count = await erasing.ServiceProvider.GetRequiredService<IShippingPersonalDataStore>()
                    .DeleteAddressesAsync(subject, Guid.CreateVersion7(), inner);
                count.ShouldBe(0);
                deleted.SetResult();
                await commit.Task;

                return count;
            },
            ct);
        await deleted.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

        await using AsyncServiceScope saving = fixture.Factory.Services.CreateAsyncScope();
        Task save = saving.ServiceProvider
            .GetRequiredService<IDeliveryAddressStore>()
            .SaveAsync(order, subject, Address, Now, ct);

        await Should.ThrowAsync<TimeoutException>(
            () => save.WaitAsync(TimeSpan.FromSeconds(3), ct),
            "an insert the erasure's range lock does not hold back lands before the audit row, " +
            "and the worker books it");

        commit.SetResult();
        await erasure.WaitAsync(TimeSpan.FromSeconds(30), ct);
        await save.WaitAsync(TimeSpan.FromSeconds(30), ct);
    }

    [Fact]
    public async Task An_address_saved_between_the_emptying_and_the_delete_waits_for_the_commit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid subject = Guid.CreateVersion7();
        OrderId order = new(Guid.CreateVersion7());
        TaskCompletionSource emptied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource commit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Only the emptying has run; the delete's own lock is not yet taken, so this lock is the only thing held.
        await using AsyncServiceScope erasing = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unit = erasing.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Task erasure = unit.ExecuteAsync(
            async inner =>
            {
                await unit.ExecuteRawAsync(
                    SqlShippingPersonalDataStore.EmptyErasedUnderSql,
                    new { SubjectId = subject, RequestId = Guid.CreateVersion7().ToString() },
                    inner);
                emptied.SetResult();
                await commit.Task;

                return 0;
            },
            ct);
        await emptied.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

        await using AsyncServiceScope saving = fixture.Factory.Services.CreateAsyncScope();
        Task save = saving.ServiceProvider
            .GetRequiredService<IDeliveryAddressStore>()
            .SaveAsync(order, subject, Address, Now, ct);

        await Should.ThrowAsync<TimeoutException>(
            () => save.WaitAsync(TimeSpan.FromSeconds(3), ct),
            "a row saved before the delete would be deleted with its shipment's list kept (ADR-146)");

        commit.SetResult();
        await erasure.WaitAsync(TimeSpan.FromSeconds(30), ct);
        await save.WaitAsync(TimeSpan.FromSeconds(30), ct);
    }

    [Fact]
    public async Task Another_customers_address_is_not_held_by_an_erasure()
    {
        // Both statements seek the subject on CustomerId's index; a scan would hold every customer's row.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid subject = Guid.CreateVersion7();
        Guid other = Guid.CreateVersion7();
        OrderId order = new(Guid.CreateVersion7());
        TaskCompletionSource deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource commit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await SaveAsync(new OrderId(Guid.CreateVersion7()), subject, Address, ct);
        await SaveAsync(order, other, Address, ct);

        await using AsyncServiceScope erasing = fixture.Factory.Services.CreateAsyncScope();
        Task erasure = erasing.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            async inner =>
            {
                int count = await erasing.ServiceProvider.GetRequiredService<IShippingPersonalDataStore>()
                    .DeleteAddressesAsync(subject, Guid.CreateVersion7(), inner);
                count.ShouldBe(1);
                deleted.SetResult();
                await commit.Task;

                return count;
            },
            ct);
        await deleted.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

        try
        {
            await SaveAsync(order, other, Address with { City = "Astana" }, ct).WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        finally
        {
            commit.SetResult();
            await erasure.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }

        (await fixture.ScalarAsync<string>(
            "SELECT Value = City FROM shipping.DeliveryAddresses WHERE OrderId = {0}",
            order.Value)).ShouldBe("Astana");
    }

    [Fact]
    public async Task A_delete_of_the_subjects_address_waits_for_the_erasure_and_does_not_deadlock_with_it()
    {
        // A delete by order takes the row and then its index entry; an erasure holding the entry alone would wait on
        // the row while the delete waited on the entry.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid subject = Guid.CreateVersion7();
        OrderId order = new(Guid.CreateVersion7());
        Guid request = Guid.CreateVersion7();
        TaskCompletionSource emptied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await SaveAsync(order, subject, Address, ct);

        await using AsyncServiceScope erasing = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unit = erasing.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Task<int> erasure = unit.ExecuteAsync(
            async inner =>
            {
                await unit.ExecuteRawAsync(
                    SqlShippingPersonalDataStore.EmptyErasedUnderSql,
                    new { SubjectId = subject, RequestId = request.ToString() },
                    inner);
                emptied.SetResult();
                await proceed.Task;

                return await erasing.ServiceProvider.GetRequiredService<IShippingPersonalDataStore>()
                    .DeleteAddressesAsync(subject, request, inner);
            },
            ct);
        await emptied.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

        await using AsyncServiceScope deleting = fixture.Factory.Services.CreateAsyncScope();
        Task delete = deleting.ServiceProvider.GetRequiredService<IDeliveryAddressStore>().DeleteAsync(order, ct);
        await Should.ThrowAsync<TimeoutException>(() => delete.WaitAsync(TimeSpan.FromSeconds(3), ct));

        proceed.SetResult();
        (await erasure.WaitAsync(TimeSpan.FromSeconds(30), ct)).ShouldBe(1);
        await delete.WaitAsync(TimeSpan.FromSeconds(30), ct);
    }

    private async Task SaveAsync(OrderId order, Guid customer, DeliveryAddress address, CancellationToken ct)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IDeliveryAddressStore>()
            .SaveAsync(order, customer, address, Now, ct);
    }
}
