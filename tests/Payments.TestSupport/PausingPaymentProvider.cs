using Payments.Application.Provider;

namespace Payments.TestSupport;

/// <summary>Holds one Start after the provider answers, between the two units with no lock held (ADR-235).</summary>
/// <remarks>The arm lives here because each scope builds its own <see cref="PausingPaymentProvider"/>.</remarks>
public sealed class ProviderGateSeam
{
    private ProviderGate? _armed;

    /// <summary>Arms the next authorisation, one gate at a time.</summary>
    public ProviderGate PauseNextStart()
    {
        ProviderGate gate = new(this);
        if (Interlocked.CompareExchange(ref _armed, gate, null) is not null)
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

    internal void Disarm(ProviderGate gate) => Interlocked.CompareExchange(ref _armed, null, gate);

    /// <summary>Takes the arm rather than reading it, so the gate is one call's, not the seam's.</summary>
    internal ProviderGate? Take() => Interlocked.Exchange(ref _armed, null);
}

/// <summary>The registered channels, each handed out behind <see cref="PausingPaymentProvider"/>.</summary>
public sealed class PausingPaymentChannels(IPaymentChannels inner, ProviderGateSeam seam) : IPaymentChannels
{
    public string Default => inner.Default;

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

        ProviderGate? gate = seam.Take();
        if (gate is not null)
            await gate.HoldAsync(ct);

        return result;
    }

    public Task VoidAsync(VoidRequest request, CancellationToken ct)
    {
        seam.ThrowIfVoidFails();

        return inner.VoidAsync(request, ct);
    }

    public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct) => inner.CapabilitiesAsync(ct);

    public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct) =>
        inner.CaptureAsync(request, ct);

    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct) =>
        inner.RefundAsync(request, ct);

    public Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct) => inner.GetAsync(reference, ct);

    public Task<ProviderPayment?> FindAsync(string key, CancellationToken ct) => inner.FindAsync(key, ct);

    public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
        inner.ReadNotification(request, now);
}

/// <summary>One armed pause; disposing releases it, so a failing test cannot leave a consumer parked.</summary>
public sealed class ProviderGate(ProviderGateSeam owner) : IDisposable
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the authorisation has answered and is waiting here.</summary>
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
