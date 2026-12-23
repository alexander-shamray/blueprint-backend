using Common.Application;

namespace Exchange.Application.Flows.GetStatus;

/// <summary>How far each flow has been read. Unpaged: two flows, and one a location another system counts.</summary>
public sealed record GetStatusQuery : IQuery<ExchangeStatus>;

/// <param name="On">Whether this deployment names a connector; where it does not, nothing below moves.</param>
public sealed record ExchangeStatus(bool On, IReadOnlyList<FlowStatus> Flows);

/// <param name="LocationId">Null for every flow but a stock one.</param>
/// <param name="LastFullAt">When the last read of everything that ended had begun.</param>
/// <param name="FullUnderWay">Whether a read of everything has pages left.</param>
/// <param name="FailingSince">When the tries that have failed since the last page began, null while none has.</param>
/// <param name="OpenRefusals">Records an owner refused and has not accepted since.</param>
public sealed record FlowStatus(
    string Flow,
    Guid? LocationId,
    DateTimeOffset? LastReadAt,
    DateTimeOffset? LastFullAt,
    DateTimeOffset? FullRequestedAt,
    bool FullUnderWay,
    DateTimeOffset? FailingSince,
    int OpenRefusals);
