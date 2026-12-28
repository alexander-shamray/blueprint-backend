using Common.Application;
using Exchange.Domain.Flows;

namespace Exchange.Application.Flows.RecordFailure;

/// <summary>A try at a page that moved nothing.</summary>
/// <param name="CursorLost">Whether the connector no longer holds the read or the cursor.</param>
public sealed record RecordFailureCommand(Guid Holder, ImportTarget Target, FlowPace Pace, bool CursorLost)
    : ICommand<Result>;
