using Common.Application;

namespace Exchange.Application.Journal.GetRefusals;

/// <summary>The open refusals, the oldest first.</summary>
/// <param name="Flow">A flow's name, or null for every one.</param>
public sealed record GetRefusalsQuery(string? Flow, string? Cursor, int Limit) : IQuery<CursorPage<RefusalDto>>;

/// <param name="ExternalId">Empty where the record had none that could be read.</param>
/// <param name="Batch">Empty for every flow but stock, and for goods that have no batch.</param>
/// <param name="Reason">The code of whoever refused the record, Catalog, Inventory or this service.</param>
/// <param name="Count">How often the record has been refused since it was last accepted.</param>
public sealed record RefusalDto(
    Guid RefusalId,
    string Flow,
    Guid? LocationId,
    string ExternalId,
    string Batch,
    string Reason,
    string? Message,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    int Count);
