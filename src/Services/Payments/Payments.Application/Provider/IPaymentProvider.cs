namespace Payments.Application.Provider;

/// <summary>§3.1's anti-corruption layer: one channel's provider in this service's vocabulary (ADR-234).</summary>
/// <remarks>
/// A transient fault throws <see cref="PaymentProviderUnavailableException"/>, never a decline. Each write carries
/// an idempotency key, so the caller's unit can be retried whole after the provider has answered.
/// </remarks>
public interface IPaymentProvider
{
    Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct);

    Task<StartResult> StartAsync(StartRequest request, CancellationToken ct);

    Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct);

    /// <summary>Releases an authorisation, or cancels a payment that has no verdict yet.</summary>
    Task VoidAsync(VoidRequest request, CancellationToken ct);

    Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct);

    /// <summary>Null where the provider holds no payment under the reference.</summary>
    Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct);

    /// <summary>Authenticates an inbound request, which is the channel's to do and never the endpoint's.</summary>
    /// <exception cref="NotificationRejectedException">It is not this channel's, or not readable.</exception>
    ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now);
}
