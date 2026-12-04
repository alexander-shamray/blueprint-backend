using Common.Infrastructure.Switching;

namespace Common.Infrastructure.Outbox;

/// <summary>The dispatcher's wake: one request, however many commits raise it before a pass takes it
/// (ADR-228).</summary>
/// <remarks>Losing a request loses no row, which <see cref="OutboxDispatcher.PollInterval"/>'s tick still
/// finds (ADR-228).</remarks>
public sealed class OutboxSignal : PassSignal;
