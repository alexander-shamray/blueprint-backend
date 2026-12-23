namespace Exchange.Domain.Flows;

/// <summary>The page a flow asks for next.</summary>
/// <param name="After">The connector's cursor, or null to read from nothing.</param>
/// <param name="Full">Whether the page is of a read of everything, a snapshot for stock.</param>
/// <param name="ReadId">The stock read the page goes on with, or null where it starts one.</param>
/// <param name="At">When the page was asked for.</param>
public sealed record FlowRead(string? After, bool Full, Guid? ReadId, DateTimeOffset At);
