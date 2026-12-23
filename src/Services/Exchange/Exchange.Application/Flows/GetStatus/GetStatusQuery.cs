using Common.Application;

namespace Exchange.Application.Flows.GetStatus;

/// <summary>How far each flow has been read and each location's sales were sent.</summary>
/// <remarks>Unpaged: two flows, and one of each kind a location, of which Inventory bounds the number (ADR-317).
/// </remarks>
public sealed record GetStatusQuery : IQuery<ExchangeStatus>;

/// <param name="On">Whether this deployment names a connector; where it does not, nothing below moves.</param>
/// <param name="OrdersWaiting">Packed orders whose documents are not written yet.</param>
public sealed record ExchangeStatus(
    bool On,
    IReadOnlyList<FlowStatus> Flows,
    int OrdersWaiting,
    IReadOnlyList<SalesStatus> Sales);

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

/// <param name="LastAnswered">The last number the source answered for, null before any.</param>
/// <param name="CountedThrough">The last document the location's figures count.</param>
/// <param name="OldestUnsentAt">When the oldest document still to be taken was written, null while none is.</param>
/// <param name="FailingSince">When the tries that have failed since the last answer began, null while none has.</param>
/// <param name="OpenRefusals">Documents a person has to resend or close.</param>
public sealed record SalesStatus(
    Guid LocationId,
    string Code,
    long LastNumber,
    long? LastAnswered,
    long CountedThrough,
    int Unsent,
    DateTimeOffset? OldestUnsentAt,
    DateTimeOffset? FailingSince,
    int OpenRefusals);
