using System.Collections.Concurrent;
using System.Diagnostics;
using Payments.Application.Orders;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.TestSupport;

/// <summary>Latching signals for when a consumer reaches Payments' record of an order, observed not timed.</summary>
public sealed class ObservedOrderStore
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _locked = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _stamping = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentQueue<long>> _lockedAt = new();

    /// <summary>Completes once <see cref="IPaymentOrderStore.LockAsync"/> holds the order's lock.</summary>
    public Task Locked(Guid order) => Signal(_locked, order).Task;

    /// <summary>
    /// Each entry to <see cref="IPaymentOrderStore.LockAsync"/> for the order, as a <see cref="Stopwatch"/> timestamp.
    /// </summary>
    public IReadOnlyList<long> LockedAt(Guid order) => [.. _lockedAt.GetOrAdd(order, _ => new())];

    /// <summary>Completes once <see cref="IPaymentOrderStore.RecordCancelledAsync"/> is entered.</summary>
    public Task Stamping(Guid order) => Signal(_stamping, order).Task;

    /// <summary>The registered store, observed.</summary>
    public IPaymentOrderStore Wrap(IPaymentOrderStore inner) => new Observed(this, inner);

    private static TaskCompletionSource Signal(ConcurrentDictionary<Guid, TaskCompletionSource> signals, Guid order) =>
        signals.GetOrAdd(order, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    private sealed class Observed(ObservedOrderStore observer, IPaymentOrderStore inner) : IPaymentOrderStore
    {
        public Task RecordPlacedAsync(
            OrderId id,
            Guid customerId,
            decimal total,
            decimal authorisationAmount,
            string currency,
            DateTimeOffset placedAt,
            IReadOnlyList<Guid> erasedUnder,
            string? channel,
            CancellationToken ct) =>
            inner.RecordPlacedAsync(
                id,
                customerId,
                total,
                authorisationAmount,
                currency,
                placedAt,
                erasedUnder,
                channel,
                ct);

        public Task RecordAmendedAsync(
            OrderId id,
            int revision,
            decimal total,
            string currency,
            CancellationToken ct) =>
            inner.RecordAmendedAsync(id, revision, total, currency, ct);

        public Task RecordCancelledAsync(OrderId id, DateTimeOffset cancelledAt, CancellationToken ct)
        {
            Signal(observer._stamping, id.Value).TrySetResult();
            return inner.RecordCancelledAsync(id, cancelledAt, ct);
        }

        public Task RecordDispatchedAsync(OrderId id, DateTimeOffset dispatchedAt, CancellationToken ct) =>
            inner.RecordDispatchedAsync(id, dispatchedAt, ct);

        public async Task<PaymentOrderRecord?> LockAsync(OrderId id, CancellationToken ct)
        {
            observer._lockedAt.GetOrAdd(id.Value, _ => new()).Enqueue(Stopwatch.GetTimestamp());
            PaymentOrderRecord? record = await inner.LockAsync(id, ct);

            // Raised once the lock is held, so a caller that writes the record next queues behind it.
            Signal(observer._locked, id.Value).TrySetResult();
            return record;
        }

        public Task RecordRepricedAsync(
            OrderId id,
            int attempt,
            decimal total,
            decimal authorisationAmount,
            string currency,
            CancellationToken ct) =>
            inner.RecordRepricedAsync(id, attempt, total, authorisationAmount, currency, ct);

        public Task RecordAttemptEndedAsync(OrderId id, int attempt, DateTimeOffset endedAt, CancellationToken ct) =>
            inner.RecordAttemptEndedAsync(id, attempt, endedAt, ct);

        public Task RecordSupplementAsync(
            PaymentIntentId payment,
            decimal amount,
            string currency,
            CancellationToken ct) =>
            inner.RecordSupplementAsync(payment, amount, currency, ct);

        public Task ApplySupplementAsync(PaymentIntentId payment, int revision, CancellationToken ct) =>
            inner.ApplySupplementAsync(payment, revision, ct);

        public Task CloseSupplementAsync(PaymentIntentId payment, DateTimeOffset closedAt, CancellationToken ct) =>
            inner.CloseSupplementAsync(payment, closedAt, ct);

        public Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            inner.AnonymiseCustomerAsync(subjectId, requestId, ct);

        public Task<int> AnonymiseOrderAsync(OrderId id, Guid customerId, CancellationToken ct) =>
            inner.AnonymiseOrderAsync(id, customerId, ct);
    }
}
