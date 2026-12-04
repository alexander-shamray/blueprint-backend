using Common.Infrastructure.Switching;

namespace Shipping.Infrastructure.Fulfilment;

/// <summary><see cref="FulfilmentWorker"/>'s wake, raised by <see cref="FulfilmentCommitInterceptor"/>
/// (ADR-233).</summary>
public sealed class FulfilmentSignal : PassSignal;
