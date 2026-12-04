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

    internal void Disarm(ProviderGate gate) => Interlocked.CompareExchange(ref _armed, null, gate);

    /// <summary>Takes the arm rather than reading it, so the gate is one call's, not the seam's.</summary>
    internal ProviderGate? Take() => Interlocked.Exchange(ref _armed, null);
}

/// <summary>The registered channels, each handed out behind <see cref="PausingPaymentProvider"/>.</summary>
public sealed class PausingPaymentChannels(IPaymentChannels inner, ProviderGateSeam seam) : IPaymentChannels
{
    public string Default => inner.Default;

    public IPaymentProvider For(string channel) => new PausingPaymentProvider(inner.For(channel), seam);
}

/// <summary>The registered adapter, paused after it answers by <see cref="ProviderGateSeam"/>.</summary>
public sealed class PausingPaymentProvider(IPaymentProvider inner, ProviderGateSeam seam) : IPaymentProvider
{
    public async Task<StartResult> StartAsync(StartRequest request, CancellationToken ct)
    {
        StartResult result = await inner.StartAsync(request, ct);

        ProviderGate? gate = seam.Take();
        if (gate is not null)
            await gate.HoldAsync(ct);

        return result;
    }

    public Task VoidAsync(VoidRequest request, CancellationToken ct) => inner.VoidAsync(request, ct);

    public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct) => inner.CapabilitiesAsync(ct);

    public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct) =>
        inner.CaptureAsync(request, ct);

    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct) =>
        inner.RefundAsync(request, ct);

    public Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct) => inner.GetAsync(reference, ct);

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
