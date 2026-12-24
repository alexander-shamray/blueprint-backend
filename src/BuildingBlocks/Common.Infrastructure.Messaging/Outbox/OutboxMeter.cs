namespace Common.Infrastructure.Outbox;

/// <summary>The meter §13.6's outbox gauges are on, registered by each publishing service.</summary>
/// <remarks>It must sit under the service prefix §13.2 registers, or nothing collects these gauges.</remarks>
public sealed record OutboxMeter(string Name);
