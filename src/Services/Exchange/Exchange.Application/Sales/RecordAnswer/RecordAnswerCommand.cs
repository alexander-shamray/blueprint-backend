using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordAnswer;

/// <summary>What the source said of a document, or of one status of it.</summary>
/// <param name="Lease">The location's turn it was sent in; an answer that outlived it moves nothing.</param>
/// <param name="StatusAt">When the status that was sent had happened, or null where it was the document.</param>
/// <param name="Refusal">Null where it was taken.</param>
public sealed record RecordAnswerCommand(
    Guid LocationId,
    DateTimeOffset Lease,
    DocumentId Document,
    DateTimeOffset? StatusAt,
    SaleRefusal? Refusal)
    : ICommand<Result>;
