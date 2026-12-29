using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Orders;
using Payments.Domain.Orders;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

[Collection(nameof(IntegrationCollection))]
public sealed class PaymentOrderStoreTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Placed = new(2026, 9, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cancelled = Placed.AddMinutes(3);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<T> InTransaction<T>(Func<IPaymentOrderStore, Task<T>> act)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        IPaymentOrderStore store = scope.ServiceProvider.GetRequiredService<IPaymentOrderStore>();
        await using IDbContextTransaction tx =
            await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        T result = await act(store);
        await tx.CommitAsync(TestContext.Current.CancellationToken);
        return result;
    }

    // Task<int>, not Task: CA1859 flags a wrapper that only ever returns the
    // Task<int> overload's result as one that should say so in its signature.
    private Task<int> InTransaction(Func<IPaymentOrderStore, Task> act) =>
        InTransaction(async s => { await act(s); return 0; });

    [Fact]
    public async Task Placed_then_cancelled_and_cancelled_then_placed_leave_the_same_row()
    {
        OrderId first = OrderId.New();
        OrderId second = OrderId.New();
        Guid customer = Guid.CreateVersion7();

        await InTransaction(s =>
            s.RecordPlacedAsync(
                first,
                customer,
                25.50m,
                28.05m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));
        await InTransaction(s => s.RecordCancelledAsync(first, Cancelled, TestContext.Current.CancellationToken));
        await InTransaction(s => s.RecordCancelledAsync(second, Cancelled, TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordPlacedAsync(
                second,
                customer,
                25.50m,
                28.05m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));

        PaymentOrderRecord? a = await InTransaction(s => s.LockAsync(first, TestContext.Current.CancellationToken));
        PaymentOrderRecord? b = await InTransaction(s => s.LockAsync(second, TestContext.Current.CancellationToken));

        a.ShouldNotBeNull();
        b.ShouldNotBeNull();
        (b with { OrderId = a.OrderId }).ShouldBe(a, "the two events commute: each fills only its own columns");
        a.IsPlaced.ShouldBeTrue();
        a.IsCancelled.ShouldBeTrue();
        a.CustomerId.ShouldBe(customer);
        a.TotalAmount.ShouldBe(25.50m);
        a.AuthorisationAmount.ShouldBe(28.05m, "the bound AuthorisePayment is compared with (ADR-315)");
        a.Currency.ShouldBe("EUR");
        a.Channel.ShouldBeNull("the order named none");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_placement_keeps_the_channel_its_order_named_whatever_came_first(bool amendedFirst)
    {
        OrderId order = OrderId.New();
        if (amendedFirst)
        {
            await InTransaction(s =>
                s.RecordAmendedAsync(order, 1, 24.10m, "EUR", TestContext.Current.CancellationToken));
        }

        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                Guid.CreateVersion7(),
                25.50m,
                28.05m,
                "EUR",
                Placed,
                [],
                "cash",
                TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordRepricedAsync(order, 2, 26m, 29m, "EUR", TestContext.Current.CancellationToken));

        (await InTransaction(s => s.LockAsync(order, TestContext.Current.CancellationToken)))!
            .Channel.ShouldBe("cash", "each attempt and supplement is opened on it");
    }

    [Fact]
    public async Task A_despatch_keeps_its_first_instant_and_commutes_with_the_placement()
    {
        OrderId order = OrderId.New();

        await InTransaction(s => s.RecordDispatchedAsync(order, Cancelled, TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                Guid.CreateVersion7(),
                25.50m,
                28.05m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordDispatchedAsync(order, Cancelled.AddHours(1), TestContext.Current.CancellationToken));
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        record.ShouldNotBeNull();
        record.DispatchedAt.ShouldBe(Cancelled);
        record.IsPlaced.ShouldBeTrue();
        record.TotalAmount.ShouldBe(25.50m);
    }

    [Fact]
    public async Task An_amendment_replaces_the_total_at_its_revision_and_keeps_the_rest()
    {
        OrderId order = OrderId.New();
        Guid customer = Guid.CreateVersion7();

        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                customer,
                25.50m,
                28.05m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordAmendedAsync(order, 2, 24.10m, "EUR", TestContext.Current.CancellationToken));
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        record.ShouldNotBeNull();
        record.TotalAmount.ShouldBe(24.10m, "despatch captures the record's total (ADR-322)");
        record.Revision.ShouldBe(2);
        record.AuthorisationAmount.ShouldBe(28.05m, "what was held does not move");
        record.CustomerId.ShouldBe(customer);
        record.IsPlaced.ShouldBeTrue();
    }

    [Fact]
    public async Task A_record_placed_before_the_authorisation_amount_keeps_its_placed_total_as_that_amount()
    {
        // ADR-315's reader takes the total where the column is null; an amendment must not move what it reads.
        OrderId order = OrderId.New();
        Guid customer = Guid.CreateVersion7();
        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                customer,
                25.50m,
                25.50m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));
        await fixture.ExecuteAsync(
            "UPDATE payments.PaymentOrders SET AuthorisationAmount = NULL WHERE OrderId = {0}",
            order.Value);

        await InTransaction(s =>
            s.RecordAmendedAsync(order, 1, 24.10m, "EUR", TestContext.Current.CancellationToken));
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        record.ShouldNotBeNull();
        record.TotalAmount.ShouldBe(24.10m);
        record.AmountToAuthorise.ShouldBe(25.50m);
    }

    [Fact]
    public async Task A_placement_after_an_amendment_keeps_the_amended_total()
    {
        // §9.4 orders nothing between two deliveries: the placement is older than the amendment, whatever arrives.
        OrderId order = OrderId.New();
        Guid customer = Guid.CreateVersion7();

        await InTransaction(s =>
            s.RecordAmendedAsync(order, 1, 24.10m, "EUR", TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                customer,
                25.50m,
                28.05m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        record.ShouldNotBeNull();
        record.TotalAmount.ShouldBe(24.10m);
        record.Revision.ShouldBe(1);
        record.AuthorisationAmount.ShouldBe(28.05m);
        record.CustomerId.ShouldBe(customer);
        record.IsPlaced.ShouldBeTrue();
    }

    private Task<int> Place(OrderId order, Guid customer, decimal total, decimal authorisation) =>
        InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                customer,
                total,
                authorisation,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));

    private Task<int> Reprice(OrderId order, int attempt, decimal total, decimal authorisation) =>
        InTransaction(s =>
            s.RecordRepricedAsync(
                order,
                attempt,
                total,
                authorisation,
                "EUR",
                TestContext.Current.CancellationToken));

    private Task<int> End(OrderId order, int attempt, DateTimeOffset endedAt) =>
        InTransaction(s =>
            s.RecordAttemptEndedAsync(order, attempt, endedAt, TestContext.Current.CancellationToken));

    private async Task<PaymentOrderRecord> Read(OrderId order)
    {
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        return record.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_repricing_replaces_both_amounts_and_the_attempt()
    {
        OrderId order = OrderId.New();
        await Place(order, Guid.CreateVersion7(), 40m, 45m);

        await Reprice(order, 2, 50m, 56m);
        PaymentOrderRecord record = await Read(order);

        record.TotalAmount.ShouldBe(50m);
        record.AuthorisationAmount.ShouldBe(56m);
        record.Attempt.ShouldBe(2);
        record.IsPlaced.ShouldBeTrue();
    }

    [Fact]
    public async Task A_repricing_already_passed_changes_nothing()
    {
        OrderId order = OrderId.New();
        await Reprice(order, 3, 60m, 66m);

        await Reprice(order, 2, 50m, 56m);
        PaymentOrderRecord record = await Read(order);

        record.TotalAmount.ShouldBe(60m);
        record.AuthorisationAmount.ShouldBe(66m);
        record.Attempt.ShouldBe(3);
    }

    [Fact]
    public async Task A_placement_after_its_repricing_keeps_the_new_amounts()
    {
        OrderId order = OrderId.New();
        Guid customer = Guid.CreateVersion7();
        await Reprice(order, 2, 50m, 56m);

        await Place(order, customer, 40m, 45m);
        PaymentOrderRecord record = await Read(order);

        record.TotalAmount.ShouldBe(50m);
        record.AuthorisationAmount.ShouldBe(56m);
        record.Attempt.ShouldBe(2);
        record.CustomerId.ShouldBe(customer);
        record.PlacedAt.ShouldBe(Placed);
    }

    [Fact]
    public async Task A_repricing_that_arrives_after_an_amendment_keeps_the_amended_total()
    {
        // §9.4 orders nothing between two deliveries, and only a confirmed order is amended: the repricing is older.
        OrderId order = OrderId.New();
        await InTransaction(s =>
            s.RecordAmendedAsync(order, 1, 48m, "EUR", TestContext.Current.CancellationToken));

        await Reprice(order, 2, 50m, 56m);
        PaymentOrderRecord record = await Read(order);

        record.TotalAmount.ShouldBe(48m);
        record.AuthorisationAmount.ShouldBe(56m);
        record.Attempt.ShouldBe(2);
    }

    [Fact]
    public async Task An_amendment_after_a_repricing_keeps_what_the_repricing_held()
    {
        OrderId order = OrderId.New();
        await Place(order, Guid.CreateVersion7(), 40m, 45m);
        await Reprice(order, 2, 50m, 56m);

        await InTransaction(s =>
            s.RecordAmendedAsync(order, 1, 48m, "EUR", TestContext.Current.CancellationToken));
        await Place(order, Guid.CreateVersion7(), 40m, 45m);
        PaymentOrderRecord record = await Read(order);

        record.TotalAmount.ShouldBe(48m);
        record.AuthorisationAmount.ShouldBe(56m);
    }

    [Fact]
    public async Task The_highest_ended_attempt_stands()
    {
        OrderId order = OrderId.New();

        await InTransaction(s =>
            s.RecordAttemptEndedAsync(order, 2, Cancelled, TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordAttemptEndedAsync(order, 1, Cancelled.AddHours(1), TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordAttemptEndedAsync(order, 2, Cancelled.AddHours(2), TestContext.Current.CancellationToken));
        PaymentOrderRecord record = await Read(order);

        record.EndedAttempt.ShouldBe(2);
        record.AttemptEndedAt.ShouldBe(Cancelled);
        record.Attempt.ShouldBe(1, "an end opens no attempt");
        record.IsPlaced.ShouldBeFalse();
    }

    [Fact]
    public async Task Each_attempts_end_is_recorded_beside_the_placement()
    {
        OrderId order = OrderId.New();
        await Place(order, Guid.CreateVersion7(), 40m, 45m);

        await End(order, 1, Cancelled);
        PaymentOrderRecord first = await Read(order);
        await End(order, 2, Cancelled.AddHours(1));
        PaymentOrderRecord second = await Read(order);

        first.EndedAttempt.ShouldBe(1);
        first.AttemptEndedAt.ShouldBe(Cancelled);
        second.EndedAttempt.ShouldBe(2);
        second.AttemptEndedAt.ShouldBe(Cancelled.AddHours(1));
        second.TotalAmount.ShouldBe(40m);
        second.AuthorisationAmount.ShouldBe(45m);
        second.PlacedAt.ShouldBe(Placed);
    }

    [Fact]
    public async Task A_placement_that_arrives_last_keeps_all_that_came_before_it()
    {
        OrderId order = OrderId.New();
        await InTransaction(s => s.RecordCancelledAsync(order, Cancelled, TestContext.Current.CancellationToken));
        await End(order, 1, Cancelled.AddHours(1));
        await Reprice(order, 2, 50m, 56m);

        await Place(order, Guid.CreateVersion7(), 40m, 45m);
        PaymentOrderRecord record = await Read(order);

        record.TotalAmount.ShouldBe(50m);
        record.AuthorisationAmount.ShouldBe(56m);
        record.Attempt.ShouldBe(2);
        record.EndedAttempt.ShouldBe(1);
        record.AttemptEndedAt.ShouldBe(Cancelled.AddHours(1));
        record.CancelledAt.ShouldBe(Cancelled);
        record.PlacedAt.ShouldBe(Placed);
    }

    [Fact]
    public async Task A_row_of_the_shape_before_is_on_its_first_attempt()
    {
        OrderId order = OrderId.New();
        await fixture.ExecuteAsync(
            "INSERT INTO payments.PaymentOrders (OrderId, TotalAmount, Currency) VALUES ({0}, 40, 'EUR')",
            order.Value);

        PaymentOrderRecord record = await Read(order);

        record.Attempt.ShouldBe(1);
        record.EndedAttempt.ShouldBeNull();
        record.AttemptEndedAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_cancellation_with_no_placement_is_a_tombstone_that_is_not_placed()
    {
        OrderId order = OrderId.New();

        await InTransaction(s => s.RecordCancelledAsync(order, Cancelled, TestContext.Current.CancellationToken));
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        record.ShouldNotBeNull();
        record.IsPlaced.ShouldBeFalse();
        record.IsCancelled.ShouldBeTrue();
        record.CustomerId.ShouldBeNull();
    }

    [Fact]
    public async Task A_redelivered_placement_writes_the_same_values_and_one_row()
    {
        OrderId order = OrderId.New();
        Guid customer = Guid.CreateVersion7();

        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                customer,
                10m,
                10m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordPlacedAsync(
                order,
                customer,
                10m,
                10m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken));

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM payments.PaymentOrders WHERE OrderId = {0}",
            order.Value))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_second_cancellation_keeps_the_first_instant()
    {
        OrderId order = OrderId.New();

        await InTransaction(s => s.RecordCancelledAsync(order, Cancelled, TestContext.Current.CancellationToken));
        await InTransaction(s =>
            s.RecordCancelledAsync(order, Cancelled.AddHours(1), TestContext.Current.CancellationToken));
        PaymentOrderRecord? record = await InTransaction(s =>
            s.LockAsync(order, TestContext.Current.CancellationToken));

        record!.CancelledAt.ShouldBe(Cancelled, "the order was cancelled once; a redelivery does not move when");
    }

    [Fact]
    public async Task An_unknown_order_locks_nothing_and_reads_null()
    {
        (await InTransaction(s => s.LockAsync(OrderId.New(), TestContext.Current.CancellationToken))).ShouldBeNull();
    }

    [Fact]
    public async Task The_store_refuses_to_run_outside_a_transaction()
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IPaymentOrderStore store = scope.ServiceProvider.GetRequiredService<IPaymentOrderStore>();

        await Should.ThrowAsync<InvalidOperationException>(() =>
            store.LockAsync(OrderId.New(), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Races two transactions' first writes for fresh orders at a shared gate, so only the key-range lock on
    /// <see cref="SqlPaymentOrderStore"/> serialises them (§6.3).
    /// </summary>
    private async Task RaceConcurrentFirstWritesAsync(
        Func<IPaymentOrderStore, OrderId, Task> first,
        Func<IPaymentOrderStore, OrderId, Task> second,
        Func<OrderId, Task> assertLanded)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            OrderId order = OrderId.New();
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task RunAsync(Func<IPaymentOrderStore, OrderId, Task> act)
            {
                await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
                PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
                IPaymentOrderStore store = scope.ServiceProvider.GetRequiredService<IPaymentOrderStore>();
                await using IDbContextTransaction tx =
                    await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);

                await gate.Task;
                await act(store, order);
                await tx.CommitAsync(TestContext.Current.CancellationToken);
            }

            Task firstTask = Task.Run(() => RunAsync(first), TestContext.Current.CancellationToken);
            Task secondTask = Task.Run(() => RunAsync(second), TestContext.Current.CancellationToken);

            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
            gate.SetResult();

            await Task.WhenAll(firstTask, secondTask);
            await assertLanded(order);
        }
    }

    [Fact]
    public async Task A_placement_and_a_cancellation_racing_on_one_new_order_both_land_on_it()
    {
        Guid customer = Guid.CreateVersion7();

        await RaceConcurrentFirstWritesAsync(
            (store, order) => store.RecordPlacedAsync(
                order,
                customer,
                25.50m,
                25.50m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken),
            (store, order) => store.RecordCancelledAsync(order, Cancelled, TestContext.Current.CancellationToken),
            async order =>
            {
                PaymentOrderRecord? record =
                    await InTransaction(s => s.LockAsync(order, TestContext.Current.CancellationToken));

                record.ShouldNotBeNull();
                record.IsPlaced.ShouldBeTrue();
                record.IsCancelled.ShouldBeTrue();
            });
    }

    [Fact]
    public async Task Two_placements_racing_on_one_new_order_leave_exactly_one_row()
    {
        Guid customer = Guid.CreateVersion7();

        await RaceConcurrentFirstWritesAsync(
            (store, order) => store.RecordPlacedAsync(
                order,
                customer,
                25.50m,
                25.50m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken),
            (store, order) => store.RecordPlacedAsync(
                order,
                customer,
                25.50m,
                25.50m,
                "EUR",
                Placed,
                [],
                null,
                TestContext.Current.CancellationToken),
            async order =>
            {
                (await fixture.ScalarAsync<int>(
                    "SELECT Value = COUNT(*) FROM payments.PaymentOrders WHERE OrderId = {0}",
                    order.Value))
                    .ShouldBe(1, "the loser's insert updated the winner's row instead of failing on the key");
            });
    }
}
