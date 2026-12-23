namespace Exchange.Domain.Flows;

public interface IImportFlowRepository
{
    /// <summary>The flow, held until the unit of work ends, or a new one where none has been read.</summary>
    Task<ImportFlow> GetOrAddForUpdateAsync(FlowKey id, FlowKind kind, Guid? locationId, CancellationToken ct);
}
