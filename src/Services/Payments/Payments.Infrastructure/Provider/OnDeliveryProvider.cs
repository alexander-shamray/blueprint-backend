using Payments.Application;
using Payments.Application.Provider;

namespace Payments.Infrastructure.Provider;

/// <summary>A channel with no provider: its money is collected on delivery and reported (ADR-271).</summary>
/// <remarks>
/// A capture, a void and a read by reference fault (ADR-271), since no payment of its own asks for one: a channel's
/// name that changed kind under its open payments would otherwise record a provider's hold as released.
/// </remarks>
internal sealed class OnDeliveryProvider(PaymentChannelSettings channel) : IPaymentProvider
{
    // ReadByKey, so a cancelled payment with no answer is found to hold nothing and is not started again (ADR-253).
    private static readonly ProviderCapabilities Capabilities =
        new(HoldBeforeCapture: false, PartialCapture: false, PartialRefund: true, Void: false, ReadByKey: true);

    public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct) => Task.FromResult(Capabilities);

    /// <summary>Referred to by the order's id, which whoever collects the money already knows; a supplement by that and
    /// its sequence (ADR-372).</summary>
    public Task<StartResult> StartAsync(StartRequest request, CancellationToken ct) =>
        Task.FromResult<StartResult>(new StartResult.OnDelivery(request.Payment));

    public Task<ProviderPayment?> FindAsync(string key, CancellationToken ct) =>
        Task.FromResult<ProviderPayment?>(null);

    /// <summary>A person hands the money back, and the report that they did settles the refund.</summary>
    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct) =>
        Task.FromResult<RefundResult>(new RefundResult.AwaitingReport());

    public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct) =>
        Task.FromException<CaptureResult>(HoldsNothing(request.Reference));

    public Task VoidAsync(VoidRequest request, CancellationToken ct) =>
        Task.FromException(HoldsNothing(request.Reference));

    public Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct) =>
        Task.FromException<ProviderPayment?>(HoldsNothing(reference));

    public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
        HttpPaymentProvider.ReadSigned(request, channel, now);

    private PaymentMismatchException HoldsNothing(string reference) =>
        new($"Channel '{channel.Name}' is collected on delivery and holds no payment {reference}.");
}
