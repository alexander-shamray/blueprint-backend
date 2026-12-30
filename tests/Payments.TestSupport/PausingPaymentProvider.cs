using Payments.Application.Provider;

namespace Payments.TestSupport;

/// <summary>Holds one call after the provider answers it: a Start or a read with no lock held (ADR-235), a void with
/// the order's.</summary>
/// <remarks>The arm lives here because each scope builds its own <see cref="PausingPaymentProvider"/>.</remarks>
public sealed class ProviderGateSeam
{
    private ProviderGate? _start;
    private ProviderGate? _read;
    private ProviderGate? _void;

    /// <summary>Arms the next authorisation, one gate at a time.</summary>
    public ProviderGate PauseNextStart() => Arm(ref _start);

    /// <summary>Arms the next read by reference on the same terms.</summary>
    public ProviderGate PauseNextRead() => Arm(ref _read);

    /// <summary>Arms the next void on the same terms.</summary>
    public ProviderGate PauseNextVoid() => Arm(ref _void);

    private ProviderGate Arm(ref ProviderGate? armed)
    {
        ProviderGate gate = new(this);
        if (Interlocked.CompareExchange(ref armed, gate, null) is not null)
            throw new InvalidOperationException("A provider gate is already armed.");

        return gate;
    }

    private int _startFaults;
    private int _voidFaults;
    private int _faultsFired;
    private int _unknownChannels;

    /// <summary>How many armed faults a call has taken.</summary>
    public int FaultsFired => Volatile.Read(ref _faultsFired);

    /// <summary>How many lookups named a channel the host does not configure, one per consumer attempt.</summary>
    public int UnknownChannels => Volatile.Read(ref _unknownChannels);

    /// <summary>Fails the next Start before it reaches the wire, so the hop's breaker counts nothing.</summary>
    public void FailNextStart() => Interlocked.Exchange(ref _startFaults, 1);

    /// <summary>Fails the next void on the same terms.</summary>
    public void FailNextVoid() => Interlocked.Exchange(ref _voidFaults, 1);

    /// <summary>Drops a fault no call took and the count; the fixture's reset calls it.</summary>
    public void Reset()
    {
        Interlocked.Exchange(ref _startFaults, 0);
        Interlocked.Exchange(ref _voidFaults, 0);
        Interlocked.Exchange(ref _faultsFired, 0);
        Interlocked.Exchange(ref _unknownChannels, 0);
    }

    internal void CountUnknownChannel() => Interlocked.Increment(ref _unknownChannels);

    internal void ThrowIfStartFails() => ThrowIfArmed(ref _startFaults);

    internal void ThrowIfVoidFails() => ThrowIfArmed(ref _voidFaults);

    private void ThrowIfArmed(ref int armed)
    {
        if (Interlocked.Exchange(ref armed, 0) == 0)
            return;

        Interlocked.Increment(ref _faultsFired);
        throw new PaymentProviderUnavailableException("Injected provider fault.");
    }

    internal void Disarm(ProviderGate gate)
    {
        Interlocked.CompareExchange(ref _start, null, gate);
        Interlocked.CompareExchange(ref _read, null, gate);
        Interlocked.CompareExchange(ref _void, null, gate);
    }

    internal Task HoldStartAsync(CancellationToken ct) => HoldAsync(ref _start, ct);

    internal Task HoldReadAsync(CancellationToken ct) => HoldAsync(ref _read, ct);

    internal Task HoldVoidAsync(CancellationToken ct) => HoldAsync(ref _void, ct);

    // Takes the arm rather than reading it, so the gate is one call's, not the seam's.
    private static Task HoldAsync(ref ProviderGate? armed, CancellationToken ct) =>
        Interlocked.Exchange(ref armed, null)?.HoldAsync(ct) ?? Task.CompletedTask;
}

/// <summary>The registered channels, each handed out behind <see cref="PausingPaymentProvider"/>.</summary>
public sealed class PausingPaymentChannels(IPaymentChannels inner, ProviderGateSeam seam) : IPaymentChannels
{
    public string Default => inner.Default;

    public IReadOnlyList<PaymentChannel> Offered => inner.Offered;

    public bool Offers(string channel) => inner.Offers(channel);

    public bool Holds(string channel) => inner.Holds(channel);

    public IPaymentProvider For(string channel)
    {
        try
        {
            return new PausingPaymentProvider(inner.For(channel), seam);
        }
        catch (UnknownPaymentChannelException)
        {
            seam.CountUnknownChannel();
            throw;
        }
    }

    public ProviderNotification ReadNotification(
        string channel,
        ProviderNotificationRequest request,
        DateTimeOffset now) =>
        inner.ReadNotification(channel, request, now);
}

/// <summary>The registered adapter, paused after it answers by <see cref="ProviderGateSeam"/>.</summary>
public sealed class PausingPaymentProvider(IPaymentProvider inner, ProviderGateSeam seam) : IPaymentProvider
{
    public async Task<StartResult> StartAsync(StartRequest request, CancellationToken ct)
    {
        seam.ThrowIfStartFails();

        StartResult result = await inner.StartAsync(request, ct);
        await seam.HoldStartAsync(ct);
        return result;
    }

    public async Task VoidAsync(VoidRequest request, CancellationToken ct)
    {
        seam.ThrowIfVoidFails();

        await inner.VoidAsync(request, ct);
        await seam.HoldVoidAsync(ct);
    }

    public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct) => inner.CapabilitiesAsync(ct);

    public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct) =>
        inner.CaptureAsync(request, ct);

    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct) =>
        inner.RefundAsync(request, ct);

    public async Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct)
    {
        ProviderPayment? payment = await inner.GetAsync(reference, ct);
        await seam.HoldReadAsync(ct);
        return payment;
    }

    public Task<ProviderPayment?> FindAsync(string key, CancellationToken ct) => inner.FindAsync(key, ct);

    public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
        inner.ReadNotification(request, now);
}

/// <summary>One armed pause; disposing releases it, so a failing test cannot leave a consumer parked.</summary>
public sealed class ProviderGate(ProviderGateSeam owner) : IDisposable
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the provider has answered the call, which is waiting here.</summary>
    public Task Reached => _reached.Task;

    public void Release() => _released.TrySetResult();

    public void Dispose()
    {
        owner.Disarm(this);
        Release();
    }

    internal async Task HoldAsync(CancellationToken ct)
    {
        _reached.TrySetResult();
        await _released.Task.WaitAsync(ct);
    }
}
