using Common.Infrastructure.Switching;

namespace Shipping.Infrastructure.Tracking;

/// <summary><see cref="TrackingWorker"/>'s wake, raised by <see cref="TrackingCommitInterceptor"/>
/// (ADR-233).</summary>
public sealed class TrackingSignal : PassSignal;
