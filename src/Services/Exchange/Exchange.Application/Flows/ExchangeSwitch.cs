namespace Exchange.Application.Flows;

/// <summary>Whether this deployment names a connector (ADR-368).</summary>
public sealed record ExchangeSwitch(bool On);
