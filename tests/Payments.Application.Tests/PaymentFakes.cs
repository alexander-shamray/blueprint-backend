using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Tests;

/// <summary>The order store as an authorisation's two units use it: one record, and a count of its locks.</summary>
internal sealed class LockingOrderStore : IPaymentOrderStore
{
    public PaymentOrderRecord? Record { get; set; }

    public int LockCalls { get; private set; }

    public Task<PaymentOrderRecord?> LockAsync(OrderId id, CancellationToken ct)
    {
        LockCalls++;
        return Task.FromResult(Record);
    }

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
        throw new NotSupportedException("Not exercised on the authorise path.");

    public Task RecordCancelledAsync(OrderId id, DateTimeOffset cancelledAt, CancellationToken ct)
    {
        // The stamp takes the lock, as the statement does.
        LockCalls++;
        PaymentOrderRecord before = Record ?? new PaymentOrderRecord(id, null, null, null, null, null);
        Record = before with { CancelledAt = before.CancelledAt ?? cancelledAt };
        return Task.CompletedTask;
    }

    public Task RecordDispatchedAsync(OrderId id, DateTimeOffset dispatchedAt, CancellationToken ct)
    {
        PaymentOrderRecord before = Record ?? new PaymentOrderRecord(id, null, null, null, null, null);
        Record = before with { DispatchedAt = before.DispatchedAt ?? dispatchedAt };
        return Task.CompletedTask;
    }

    /// <summary>Each amendment written, in order; the record takes its total and revision as the table would.</summary>
    public List<(int Revision, decimal Total)> Amended { get; } = [];

    public Task RecordAmendedAsync(OrderId id, int revision, decimal total, string currency, CancellationToken ct)
    {
        Amended.Add((revision, total));
        PaymentOrderRecord before = Record ?? new PaymentOrderRecord(id, null, null, currency, null, null);
        Record = before with
        {
            AuthorisationAmount = before.AuthorisationAmount ?? before.TotalAmount,
            TotalAmount = total,
            Revision = revision
        };
        return Task.CompletedTask;
    }

    /// <summary>Each repricing written, with the locks taken before it.</summary>
    public List<(int Attempt, decimal Total, decimal Authorisation, string Currency, int LocksBefore)> Repriced
    {
        get;
    } = [];

    public Task RecordRepricedAsync(
        OrderId id,
        int attempt,
        decimal total,
        decimal authorisationAmount,
        string currency,
        CancellationToken ct)
    {
        Repriced.Add((attempt, total, authorisationAmount, currency, LockCalls));
        PaymentOrderRecord before = Record ?? new PaymentOrderRecord(id, null, null, null, null, null);
        if (before.Attempt < attempt)
        {
            Record = before with
            {
                Attempt = attempt,
                TotalAmount = before.Revision is null ? total : before.TotalAmount,
                AuthorisationAmount = authorisationAmount,
                Currency = currency
            };
        }

        return Task.CompletedTask;
    }

    public Task RecordAttemptEndedAsync(OrderId id, int attempt, DateTimeOffset endedAt, CancellationToken ct)
    {
        PaymentOrderRecord before = Record ?? new PaymentOrderRecord(id, null, null, null, null, null);
        if (before.EndedAttempt is null || before.EndedAttempt < attempt)
            Record = before with { EndedAttempt = attempt, AttemptEndedAt = endedAt };

        return Task.CompletedTask;
    }

    /// <summary>The supplements as the table would hold them, on the record every lock hands out.</summary>
    public Task RecordSupplementAsync(PaymentIntentId payment, decimal amount, string currency, CancellationToken ct)
    {
        Put(payment, s => s with { Amount = s.Amount ?? amount, Currency = s.Currency ?? currency });
        return Task.CompletedTask;
    }

    public Task ApplySupplementAsync(PaymentIntentId payment, int revision, CancellationToken ct)
    {
        Put(payment, s => s with { AppliedRevision = s.AppliedRevision ?? revision });
        return Task.CompletedTask;
    }

    public Task CloseSupplementAsync(PaymentIntentId payment, DateTimeOffset closedAt, CancellationToken ct)
    {
        Put(payment, s => s with { ClosedAt = s.ClosedAt ?? closedAt });
        return Task.CompletedTask;
    }

    private void Put(PaymentIntentId payment, Func<PaymentSupplement, PaymentSupplement> change)
    {
        PaymentOrderRecord record = Record ?? new PaymentOrderRecord(payment.Order, null, null, null, null, null);
        PaymentSupplement held = record.SupplementOf(payment) ?? new(payment.Sequence, null, null, null);
        Record = record with
        {
            Supplements = [.. record.Supplements.Where(s => s.Sequence != payment.Sequence), change(held)]
        };
    }

    public Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
        throw new NotSupportedException("Not exercised on the authorise path.");

    public Task<int> AnonymiseOrderAsync(OrderId id, Guid customerId, CancellationToken ct) =>
        throw new NotSupportedException("Not exercised on the authorise path.");
}

/// <summary>Tells a read made before the lock from one made after, through the store it is handed.</summary>
internal sealed class RecordingIntents(LockingOrderStore orders) : IPaymentIntentRepository
{
    private readonly Dictionary<PaymentIntentId, PaymentIntent> _byId = [];

    public List<PaymentIntent> Added { get; } = [];

    public int GetCallsBeforeLock { get; private set; }

    public void Seed(PaymentIntent intent) => _byId[intent.Id] = intent;

    public Task<PaymentIntent?> GetAsync(PaymentIntentId id, CancellationToken ct)
    {
        Read();

        return Task.FromResult(_byId.GetValueOrDefault(id));
    }

    public Task<IReadOnlyList<PaymentIntent>> ListAsync(OrderId order, CancellationToken ct)
    {
        Read();
        return Task.FromResult<IReadOnlyList<PaymentIntent>>(
            [.. _byId.Values.Where(i => i.Order == order).OrderBy(i => i.Sequence)]);
    }

    private void Read()
    {
        if (orders.LockCalls == 0)
            GetCallsBeforeLock++;
    }

    public Task<PaymentIntentId?> FindAsync(string channel, string reference, CancellationToken ct)
    {
        PaymentIntent? found = _byId.Values
            .SingleOrDefault(i =>
                i.Channel == channel &&
                string.Equals(i.Reference, reference, StringComparison.Ordinal));

        return Task.FromResult(found?.Id);
    }

    public void Add(PaymentIntent intent)
    {
        Added.Add(intent);
        _byId[intent.Id] = intent;
    }
}

/// <summary>The notification log in memory, noting whether it was asked before the order's lock was taken.</summary>
internal sealed class RecordingNotificationLog(LockingOrderStore orders) : IPaymentNotificationLog
{
    public List<PaymentNotification> Rows { get; } = [];

    public int AskedBeforeLock { get; private set; }

    public Task<bool> HoldsAsync(string channel, string eventId, CancellationToken ct)
    {
        if (orders.LockCalls == 0)
            AskedBeforeLock++;

        return Task.FromResult(Rows.Any(r => r.Channel == channel && r.EventId == eventId));
    }

    public void Add(PaymentNotification notification) => Rows.Add(notification);
}

/// <summary>An order's refunds in memory, noting whether they were read before the order's lock was taken.</summary>
internal sealed class RecordingRefunds(LockingOrderStore? orders = null) : IRefundRepository
{
    public List<Refund> Rows { get; } = [];

    public List<Refund> Added { get; } = [];

    public int ReadsBeforeLock { get; private set; }

    public void Seed(Refund refund) => Rows.Add(refund);

    public Task<Refund?> GetAsync(RefundId id, CancellationToken ct)
    {
        Read();
        return Task.FromResult(Rows.FirstOrDefault(r => r.Id == id));
    }

    public Task<IReadOnlyList<Refund>> ListAsync(PaymentIntentId payment, CancellationToken ct)
    {
        Read();
        return Task.FromResult<IReadOnlyList<Refund>>([.. Rows.Where(r => r.Payment == payment)]);
    }

    public void Add(Refund refund)
    {
        Added.Add(refund);
        Rows.Add(refund);
    }

    private void Read()
    {
        if (orders is { LockCalls: 0 })
            ReadsBeforeLock++;
    }
}

internal sealed class RecordingProvider : IPaymentProvider
{
    public StartResult Answer { get; set; } = new StartResult.Authorised("psp_default");

    public Exception? StartFault { get; set; }

    public Exception? VoidFault { get; set; }

    public RefundResult RefundAnswer { get; set; } = new RefundResult.Succeeded();

    public List<StartRequest> Requests { get; } = [];

    public List<VoidRequest> Voids { get; } = [];

    public List<RefundRequest> Refunds { get; } = [];

    public ProviderPayment? Payment { get; set; }

    public Exception? GetFault { get; set; }

    public List<string> Gets { get; } = [];

    /// <summary>Whether the channel offers the read by start key, and what it answers.</summary>
    public bool ReadByKey { get; set; }

    public ProviderPayment? Held { get; set; }

    public Exception? FindFault { get; set; }

    public List<string> Finds { get; } = [];

    /// <summary>Whether the channel takes less than it holds, and how often it was asked what it can do.</summary>
    public bool PartialCapture { get; set; } = true;

    /// <summary>Whether the channel returns less than it took.</summary>
    public bool PartialRefund { get; set; } = true;

    public Exception? RefundFault { get; set; }

    /// <summary>The payment whose refunds are refused as other requests under their ids.</summary>
    public string? MismatchedReference { get; set; }

    public int CapabilityReads { get; private set; }

    public bool HoldBeforeCapture { get; set; } = true;

    public CaptureResult CaptureAnswer { get; set; } = new CaptureResult.Captured();

    public Exception? CaptureFault { get; set; }

    public List<CaptureRequest> Captures { get; } = [];

    public Task<StartResult> StartAsync(StartRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return StartFault is null ? Task.FromResult(Answer) : Task.FromException<StartResult>(StartFault);
    }

    public Task VoidAsync(VoidRequest request, CancellationToken ct)
    {
        if (VoidFault is not null)
            return Task.FromException(VoidFault);

        Voids.Add(request);
        return Task.CompletedTask;
    }

    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct)
    {
        if (RefundFault is not null)
            return Task.FromException<RefundResult>(RefundFault);

        if (request.Reference == MismatchedReference)
            return Task.FromException<RefundResult>(new PaymentMismatchException("Another refund holds the id."));

        Refunds.Add(request);
        return Task.FromResult(RefundAnswer);
    }

    public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct)
    {
        CapabilityReads++;
        return Task.FromResult(
            new ProviderCapabilities(HoldBeforeCapture, PartialCapture, PartialRefund, true, ReadByKey));
    }

    public Task<ProviderPayment?> FindAsync(string key, CancellationToken ct)
    {
        Finds.Add(key);
        return FindFault is null ? Task.FromResult(Held) : Task.FromException<ProviderPayment?>(FindFault);
    }

    public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct)
    {
        Captures.Add(request);
        return CaptureFault is null
            ? Task.FromResult(CaptureAnswer)
            : Task.FromException<CaptureResult>(CaptureFault);
    }

    public Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct)
    {
        Gets.Add(reference);
        return GetFault is null ? Task.FromResult(Payment) : Task.FromException<ProviderPayment?>(GetFault);
    }

    public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
        throw Unused();

    private static NotSupportedException Unused() => new("No handler under test calls this operation.");
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
